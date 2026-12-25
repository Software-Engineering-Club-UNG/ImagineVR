using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace ImagineVR
{
    /// <summary>
    /// The same messages by Unity's own requests, which have a TLS of their own: docs/hosted-play.md, "The spare". What the Mac says comes as the lines
    /// of one answer that goes on, and what is said to it goes by one request after the other. Unity wants all of that asked on its main thread, so it
    /// goes on only while there are frames; nothing waits there.
    /// </summary>
    public sealed class SpareCarrier : ICarrier
    {
        public const string Path = "/v1/hosted/line";
        const int Tries = 3;

        // ------------------------------------------------------------------ whom a connection is to

        /// <summary>Asked for each new connection. If one is used again nobody is asked, and any that is still open was let through by one of these: see `Taken`.</summary>
        sealed class Holds : CertificateHandler
        {
            readonly Reach _reach;
            public Holds(Reach reach) { _reach = reach; }

            protected override bool ValidateCertificate(byte[] certificate)
            {
                if (!_reach.Takes(certificate)) return false;
                Taken.Note(_reach.Where, _reach.Shown);
                return true;
            }
        }

        /// <summary>
        /// Which certificates have been taken at which address, for as long as a connection to them may be used once more: two minutes from the end of what it was used
        /// for last, and one to be sure. Where two different ones were, nobody can say which of them a request goes to, and so none is made. (On a Mac Unity 6000.3 gives
        /// each request that has such a handler a connection of its own. Nobody has looked on a headset.)
        /// </summary>
        public static class Taken
        {
            public const double Lasts = 180.0;
            /// <summary>Only a test changes it.</summary>
            public static Func<double> Clock = () => HostedClock.Awake;
            static readonly List<(string Where, byte[] Host, double At)> All = new List<(string, byte[], double)>();

            public static void Note(string where, byte[] host)
            {
                lock (All)
                {
                    All.RemoveAll(each => Clock() - each.At > Lasts || each.Where == where && Crypto.Same(each.Host, host));
                    All.Add((where, host, Clock()));
                }
            }

            /// <summary>Whether it is known who is at the other end, now that they have answered. If nobody was asked it is the one that everything there is open to.</summary>
            public static bool Sure(Reach reach)
            {
                if (reach.Shown == null)
                {
                    lock (All)
                    {
                        var there = All.FindAll(each => each.Where == reach.Where && Clock() - each.At <= Lasts);
                        if (there.Count == 1) reach.Stands(there[0].Host);
                    }
                }
                return reach.Shown != null && Only(reach.Where, reach.Shown);
            }

            /// <summary>Whether everything that is still open to there is open to this one.</summary>
            public static bool Only(string where, byte[] host)
            {
                lock (All) return !All.Exists(each => each.Where == where && Clock() - each.At <= Lasts && !Crypto.Same(each.Host, host));
            }
        }

        // ------------------------------------------------------------------ what comes

        /// <summary>Tells each line as it is whole. More than fits into one is the end of it.</summary>
        sealed class Lines : DownloadHandlerScript
        {
            readonly SpareCarrier _of;
            readonly MemoryStream _line = new MemoryStream();
            public Lines(SpareCarrier of) : base(new byte[16384]) { _of = of; }

            protected override bool ReceiveData(byte[] data, int length)
            {
                for (int from = 0; from < length;)
                {
                    int end = Array.IndexOf(data, (byte)'\n', from, length - from), upTo = end < 0 ? length : end;
                    _line.Write(data, from, upTo - from);
                    from = upTo + 1;
                    if (_line.Length > _of.Longest * 3 / 2) { _of.Came(new WireFault("too_long")); return false; }
                    if (end < 0) break;
                    if (_line.Length > 0) _of.Came(Encoding.UTF8.GetString(_line.GetBuffer(), 0, (int)_line.Length));
                    _line.SetLength(0);
                }
                return true;
            }
        }

        sealed class Whole : DownloadHandlerScript
        {
            public readonly MemoryStream Data = new MemoryStream();
            readonly int _most;
            public Whole(int most) : base(new byte[65536]) { _most = most; }

            protected override bool ReceiveData(byte[] data, int length)
            {
                if (Data.Length + length > _most) return false;
                Data.Write(data, 0, length);
                return true;
            }
        }

        readonly Reach _reach;
        readonly Action<Action> _main;
        readonly ConcurrentQueue<object> _came = new ConcurrentQueue<object>();
        readonly SemaphoreSlim _there = new SemaphoreSlim(0);
        UnityWebRequest _line;      // the main thread's
        string _name;
        int _part;
        volatile bool _closed;

        public int Longest { private get; set; } = Wire.LongestBefore;

        SpareCarrier(Reach reach, Action<Action> main) { _reach = reach; _main = main; }

        void Came(object what)
        {
            _came.Enqueue(what);
            _there.Release();
        }

        // ------------------------------------------------------------------ opening it

        /// <summary>`main` does something on Unity's main thread, soon.</summary>
        public static async Task<ICarrier> Open(Reach reach, Action<Action> main)
        {
            var carrier = new SpareCarrier(reach, main);
            reach.Holds(carrier.Close);
            main(carrier.Begin);
            object first = await carrier.Next().ConfigureAwait(false);
            try
            {
                if (first is Exception failure) throw failure;
                // if nobody can say who that is it is closed, and with it goes that connection, so that the next try may be by a new one
                if (!Taken.Sure(reach)) throw new CarrierFailure("two_macs");
                carrier._name = MiniJson.ParseObject(first as string).Text("line");
                if (Crypto.OfHex(carrier._name, 32) == null) throw new CarrierFailure("not_a_mac");
                reach.Stage = Stage.Talking;
                return carrier;
            }
            catch (Exception)
            {
                carrier.Close();
                throw;
            }
        }

        static UnityWebRequest Asks(Reach reach, string method, string path, DownloadHandler into, byte[] body = null, string type = "application/x-ndjson") =>
            new UnityWebRequest("https://" + reach.Where + path, method, into, body != null ? new UploadHandlerRaw(body) { contentType = type } : null)
            { certificateHandler = new Holds(reach), redirectLimit = 0 };

        void Begin()
        {
            if (_closed) { Came(null); return; }
            _reach.Stage = Stage.Shaking;
            try
            {
                _line = Asks(_reach, "POST", Path, new Lines(this), Encoding.UTF8.GetBytes(_reach.Hello));
                _line.SendWebRequest().completed += _ =>
                {
                    Used();
                    Came(Ended());
                };
            }
            catch (Exception e) { Came(new CarrierFailure("spare_failed", true, e)); }
        }

        /// <summary>Something has come to its end, and Unity may use its connection once more from now on.</summary>
        void Used() { if (_reach.Shown != null) Taken.Note(_reach.Where, _reach.Shown); }

        /// <summary>The answer is over: by the Mac's will, which is null, or because of what went wrong.</summary>
        Exception Ended()
        {
            if (_reach.Another) return new CarrierFailure("another_mac");
            if (_closed || _line == null) return null;
            if (_line.result == UnityWebRequest.Result.ProtocolError) return new CarrierFailure(_line.responseCode == 401 || _line.responseCode == 404 ? "no_spare" : "not_a_mac");
            if (_line.result == UnityWebRequest.Result.Success || _name != null) return null;
            string error = _line.error ?? "";
            if (error.IndexOf("SSL", StringComparison.OrdinalIgnoreCase) >= 0 || error.IndexOf("TLS", StringComparison.OrdinalIgnoreCase) >= 0) return new CarrierFailure("spare_failed", true);
            return new CarrierFailure(_reach.Shown != null ? "cut_off" : "unreachable");
        }

        async Task<object> Next()
        {
            await _there.WaitAsync().ConfigureAwait(false);
            return _came.TryDequeue(out object what) ? what : null;
        }

        // ------------------------------------------------------------------ while it is open

        public async Task<Carried> Receive()
        {
            object what = await Next().ConfigureAwait(false);
            if (what is Exception failure) throw failure;
            if (!(what is string text)) return new Carried { Over = true };
            if (!text.StartsWith("{\"b\":", StringComparison.Ordinal)) return new Carried { Text = text, Length = text.Length };
            byte[] data;
            try { data = Convert.FromBase64String(MiniJson.ParseObject(text).Text("b") ?? ""); }
            catch (FormatException) { throw new WireFault("not_understood"); }
            return new Carried { Data = data, Length = data.Length };
        }

        /// <summary>All of it in one request. If the answer to that is lost it is sent again under the same number, and the Mac takes it once.</summary>
        public async Task Send(IReadOnlyList<object> said)
        {
            var body = new StringBuilder();
            foreach (object each in said) body.Append(each as string ?? "{\"b\":\"" + Convert.ToBase64String((byte[])each) + "\"}").Append('\n');
            byte[] lines = Encoding.UTF8.GetBytes(body.ToString());
            string part = (++_part).ToString();
            for (int tried = 1; ; tried++)
            {
                (long status, _) = await Ask("POST", Path + "/up", null, lines, null, 20, "X-Imagine-Line", _name, "X-Imagine-Part", part).ConfigureAwait(false);
                if (status >= 200 && status < 300) return;
                if (_closed || status != 0 || tried == Tries) throw new CarrierFailure("cut_off");
            }
        }

        public async Task<byte[]> Fetch(string path, string pass, int most)
        {
            Whole into = null;          // Unity wants it made on its main thread too
            (long status, bool whole) = await Ask("GET", path, () => into = new Whole(most), null, null, 20, "X-Imagine-Pass", pass).ConfigureAwait(false);
            return status == 200 && whole ? into.Data.ToArray() : null;
        }

        public async Task<(int Status, byte[] Body)> Post(HostedWishes.Upload wish)
        {
            Whole into = null;
            var headers = new List<string> { "X-Imagine-Pass", wish.Pass };
            if (wish.To != null) { headers.Add("X-Talk-To"); headers.Add(wish.To); }
            if (wish.Preferences != null) { headers.Add("X-Preferences"); headers.Add(wish.Preferences); }
            if (wish.Check != null) { headers.Add("X-Check"); headers.Add(wish.Check); }
            if (wish.Checked != null) { headers.Add("X-Checked"); headers.Add(wish.Checked); }
            (long status, bool whole) = await Ask("POST", wish.Path, () => into = new Whole(Wire.Longest), wish.Body, wish.ContentType, 35, headers.ToArray()).ConfigureAwait(false);
            return ((int)status, whole ? into.Data.ToArray() : null);
        }

        public async Task<(int Status, byte[] Body)> PostSave(HostedShelf.Upload save)
        {
            Whole into = null;
            var headers = new List<string> { "X-Imagine-Pass", save.Pass, "X-Imagine-Sha256", save.Sha256 };
            if (save.Request != null) { headers.Add("X-Imagine-Request"); headers.Add(save.Request); }
            (long status, bool whole) = await Ask("POST", save.Path, () => into = new Whole(Wire.Longest), save.Body, "application/x-ndjson", 35, headers.ToArray()).ConfigureAwait(false);
            return ((int)status, whole ? into.Data.ToArray() : null);
        }

        public async Task<(int Status, byte[] Body)> Speak(string pass, byte[] line)
        {
            Whole into = null;
            (long status, bool whole) = await Ask("POST", "/v1/speak", () => into = new Whole(Wire.Longest), line, "application/json", 15, "X-Imagine-Pass", pass).ConfigureAwait(false);
            return ((int)status, whole ? into.Data.ToArray() : null);
        }

        public async Task<(int Status, byte[] Body)> PostFeedback(string pass, byte[] body)
        {
            Whole into = null;
            (long status, bool whole) = await Ask("POST", "/v1/hosted/feedback", () => into = new Whole(Wire.Longest), body, "application/json", 15, "X-Imagine-Pass", pass).ConfigureAwait(false);
            return ((int)status, whole ? into.Data.ToArray() : null);
        }

        public async Task<(int Status, byte[] Body)> TranscribeFeedback(string pass, byte[] wav)
        {
            Whole into = null;
            (long status, bool whole) = await Ask("POST", "/v1/hosted/feedback/transcribe", () => into = new Whole(Wire.Longest), wav, "audio/wav", 30, "X-Imagine-Pass", pass).ConfigureAwait(false);
            return ((int)status, whole ? into.Data.ToArray() : null);
        }

        /// <summary>The status, or 0 if none came, and whether everything did.</summary>
        Task<(long, bool)> Ask(string method, string path, Func<DownloadHandler> into, byte[] body, string type, int timeout, params string[] headers)
        {
            var done = new TaskCompletionSource<(long, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
            _main(() =>
            {
                UnityWebRequest request = null;
                try
                {
                    if (_closed || !Taken.Only(_reach.Where, _reach.Shown)) { done.TrySetResult((0, false)); return; }
                    request = Asks(_reach, method, path, into?.Invoke(), body, type ?? "application/x-ndjson");
                    request.timeout = timeout;
                    for (int i = 0; i < headers.Length; i += 2) request.SetRequestHeader(headers[i], headers[i + 1]);
                    request.SendWebRequest().completed += _ =>
                    {
                        Used();
                        long status = request.responseCode;
                        bool whole = request.result is UnityWebRequest.Result.Success or UnityWebRequest.Result.ProtocolError;
                        request.Dispose();
                        done.TrySetResult((status, whole));
                    };
                }
                catch (Exception e)
                {
                    request?.Dispose();
                    done.TrySetException(new CarrierFailure("spare_failed", true, e));
                }
            });
            return done.Task;
        }

        public void Close()
        {
            if (_closed) return;
            _closed = true;
            Came(null);
            _main(() =>
            {
                if (_line == null) return;
                _line.Abort();
                _line.Dispose();
                _line = null;
            });
        }
    }
}
