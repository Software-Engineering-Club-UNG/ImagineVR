using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ImagineVR.Tests
{
    /// <summary>
    /// A server on this machine for tests of the headset's side of the talking: every request is
    /// noted, and answered when the test (or `Auto`) says so, which may be long after it arrived.
    /// </summary>
    public sealed class FakeServer : IDisposable
    {
        public sealed class Request
        {
            public string Method, Path, Body;
            public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            internal readonly ManualResetEvent Answered = new ManualResetEvent(false);
            internal int Status;
            internal string Reply;
            internal readonly Queue<string> Parts = new Queue<string>();
            /// <summary>The headset let go before it was fully answered.</summary>
            public volatile bool HungUp;

            /// <summary>Some of the reply, now: a stream that goes on until `Answer`, which gives the last of it.</summary>
            public void Send(string part) { lock (Parts) Parts.Enqueue(part); }

            internal string Next() { lock (Parts) return Parts.Count > 0 ? Parts.Dequeue() : null; }

            public string Header(string name) => Headers.TryGetValue(name, out string v) ? v : null;

            public void Answer(int status, string reply = "")
            {
                if (Answered.WaitOne(0)) return;
                Status = status;
                Reply = reply;
                Answered.Set();
            }
        }

        /// <summary>Answers a request as it arrives; one left unanswered waits for the test.</summary>
        public Action<Request> Auto;
        public string Url { get; }

        readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
        readonly List<Request> _requests = new List<Request>();
        volatile bool _closed;

        public FakeServer()
        {
            _listener.Start();
            Url = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port;
            new Thread(Accept) { IsBackground = true }.Start();
        }

        /// <summary>Every request so far, oldest first.</summary>
        /// <summary>What has been asked so far is let go, by a test that asks for hours.</summary>
        public void Forget() { lock (_requests) _requests.Clear(); }

        public List<Request> All { get { lock (_requests) return new List<Request>(_requests); } }

        /// <summary>Every request so far to a path, oldest first.</summary>
        public List<Request> To(string path)
        {
            lock (_requests) return _requests.FindAll(r => r.Path == path);
        }

        void Accept()
        {
            try
            {
                while (!_closed)
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    new Thread(() => Serve(client)) { IsBackground = true }.Start();
                }
            }
            catch (Exception) { /* closed */ }
        }

        void Serve(TcpClient client)
        {
            try
            {
                using (client)
                {
                    NetworkStream stream = client.GetStream();
                    var head = new StringBuilder();
                    while (!head.ToString().EndsWith("\r\n\r\n"))
                    {
                        int b = stream.ReadByte();
                        if (b < 0) return;
                        head.Append((char)b);
                    }
                    string[] lines = head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                    var request = new Request { Method = lines[0].Split(' ')[0], Path = lines[0].Split(' ')[1] };
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int colon = lines[i].IndexOf(':');
                        if (colon > 0) request.Headers[lines[i].Substring(0, colon)] = lines[i].Substring(colon + 1).Trim();
                    }
                    if (request.Header("Expect") != null) Write(stream, "HTTP/1.1 100 Continue\r\n\r\n");
                    int.TryParse(request.Header("Content-Length"), out int length);
                    var body = new MemoryStream();
                    var chunk = new byte[4096];
                    while (body.Length < length)
                    {
                        int n = stream.Read(chunk, 0, chunk.Length);
                        if (n <= 0) return;
                        body.Write(chunk, 0, n);
                    }
                    request.Body = Encoding.UTF8.GetString(body.ToArray());
                    lock (_requests) _requests.Add(request);
                    Auto?.Invoke(request);
                    bool begun = false;
                    void Flow()
                    {
                        for (string part = request.Next(); part != null; part = request.Next())
                        {
                            if (!begun) Write(stream, "HTTP/1.1 200 X\r\nContent-Type: application/x-ndjson\r\nConnection: close\r\n\r\n");
                            begun = true;
                            byte[] some = Encoding.UTF8.GetBytes(part);
                            stream.Write(some, 0, some.Length);
                        }
                    }
                    while (!request.Answered.WaitOne(20))
                    {
                        if (_closed) return;
                        Flow();
                        if (client.Client.Poll(0, SelectMode.SelectRead) && client.Available == 0) { request.HungUp = true; return; }
                    }
                    Flow();
                    byte[] reply = Encoding.UTF8.GetBytes(request.Reply);
                    if (!begun) Write(stream, "HTTP/1.1 " + request.Status + " X\r\nContent-Type: application/json\r\nContent-Length: " + reply.Length + "\r\nConnection: close\r\n\r\n");
                    stream.Write(reply, 0, reply.Length);
                }
            }
            catch (Exception) { /* the other end gave up, which some tests want */ }
        }

        static void Write(Stream stream, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }

        public void Dispose()
        {
            _closed = true;
            _listener.Stop();
        }
    }
}
