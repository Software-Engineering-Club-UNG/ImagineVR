using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ImagineVR
{
    /// <summary>Where the wearer is on the way to a Mac, for a screen to show.</summary>
    public enum LinkState
    {
        /// <summary>Nowhere. If something went wrong `MacLink.Trouble` says what.</summary>
        Idle,
        /// <summary>Connecting.</summary>
        Reaching,
        /// <summary>The Mac `Alias` is there: the wearer types the six digits that it shows.</summary>
        WantsCode,
        /// <summary>The Mac of the QR code is there: is it to be `Alias`?</summary>
        WantsYes,
        /// <summary>Showing who this is.</summary>
        Proving,
        /// <summary>It goes on by itself in `SecondsLeft`.</summary>
        Waiting,
        /// <summary>Let in. The world stands until the wearer enters.</summary>
        Lobby,
        Entering,
        Playing,
        /// <summary>The wearer has been in the world, which stands: "Reconnecting. Your world is paused.", with `SecondsLeft`.</summary>
        Paused
    }

    /// <summary>
    /// The headset's end of the line to a Mac that hosts: docs/hosted-play.md. A screen says what the wearer wants (`Choose`, `Scan`, `Type` …), asks what is to be
    /// shown (`State`, `Trouble`, `Alias` …), and calls `Tick` in every frame. All of that is for the main thread, and nothing in it waits: the network has a thread
    /// here, and those of the system.
    /// </summary>
    public sealed class MacLink : IDisposable
    {
        /// <summary>In seconds: to get there, and then until it has said hello; for one answer to what shows who we are; and until a goodbye is heard (longer while ending saves).</summary>
        const double Reaches = 5.0, Greets = 5.0, Answers = 8.0, Leaves = 2.0, LeavesEnding = 12.0;
        /// <summary>Longer than that nobody waits with the same code in hand: it is another one by then.</summary>
        const double WaitsWithCode = 30.0;
        /// <summary>The Mac counts its minute from later than we do.</summary>
        const double Grace = 5.0;
        /// <summary>One that has gone well for so long may break again without being the same fault.</summary>
        const double Healthy = 10.0;
        /// <summary>A QR code that a camera hasn't seen for so long is scanned anew.</summary>
        const double Sight = 3.0;
        const double Frame = 0.008, Slow = 1.0 / 60.0;
        static readonly double[] Pauses = { 0.5, 1.0, 2.0 };
        /// <summary>So often it is tried once more when nobody can say who has answered. (By then the Mac has closed what was open since earlier.)</summary>
        const int Doubts = 4;

        enum Way { Code, Qr, Device }

        /// <summary>Which Mac, and by what we get in.</summary>
        sealed class Aim
        {
            public string Alias, Address, Proof, Device, Secret;
            public int Port;
            public byte[] Pin, Shown;       // the only certificate that will do, and the one that was there the last time
            public Way Way;
        }

        /// <summary>One connection, from being opened on. What comes of one that isn't `_now` any more is nobody's.</summary>
        sealed class Attempt
        {
            public Reach Reach;
            public CarrierKind By;
            public ICarrier Carrier;
            public Knock Knock;
            public double Since, Asked;
            public Stage Stage;
            public bool Seated, Sending;
        }

        readonly object _gate = new object();
        readonly HeadsetSelf _me;
        readonly HostedKeep _keep;
        readonly IReplica _replica;
        readonly HeadsetTrace _trace;
        readonly Func<double> _clock;
        readonly Func<CarrierKind, Reach, Task<ICarrier>> _open;
        readonly Seat _seat;
        readonly ConcurrentQueue<Action> _main = new ConcurrentQueue<Action>();
        readonly Queue<Action> _later = new Queue<Action>();
        readonly AutoResetEvent _wake = new AutoResetEvent(false);
        readonly HashSet<string> _used = new HashSet<string>();
        readonly Thread _thread;

        Aim _aim;
        Attempt _now;
        Trouble _trouble;
        string _alias, _macBuild, _typed, _scanned;
        bool _confirmed, _spends, _once, _over, _wantsKept, _keeping;
        double? _nextAt, _leavingSince;
        double _seatedAt, _scannedAt;
        int _tries, _doubts;

        readonly IHostedSaveDisk _saveDisk;
        readonly ConcurrentQueue<(string Name, string Code)> _saveNotices = new ConcurrentQueue<(string, string)>();
        (long? SafeG, long? SafeRev, long? LastG, long? LastRev, bool Unsaved)? _lastEnd;

        /// <summary>`open` is for tests: another way to have a carrier.</summary>
        public MacLink(HeadsetSelf me, HostedKeep keep, IReplica replica, Nearby nearby, HeadsetTrace trace = null, Func<double> clock = null, Func<CarrierKind, Reach, Task<ICarrier>> open = null, IHostedSaveDisk saveDisk = null)
        {
            _me = me;
            _keep = keep;
            _replica = replica;
            Nearby = nearby;
            _trace = trace;
            _saveDisk = saveDisk;
            _clock = clock ?? (() => HostedClock.Now);
            _open = open ?? Open;
            _seat = new Seat(trace, saveDisk);
            _by = keep.Carrier;
            _byWhy = keep.CarrierWhy;
            _remembered = _by == CarrierKind.Spare;
            _checks = keep.ChecksWords;
            _thread = new Thread(Run) { IsBackground = true, Name = "mac link" };
            _thread.Start();
        }

        /// <summary>That of this headset, with all that belongs to it. Asked on the main thread.</summary>
        public static MacLink OfThisHeadset(IReplica replica)
        {
            var keep = new HostedKeep(HostedKeep.Folder(), HostService.Build);
            var disk = new HostedSaveDisk(Path.Combine(ImagineApp.Data, "worlds"));
            return new MacLink(HeadsetSelf.Here(keep.Label), keep, replica, new Nearby(), new HeadsetTrace(SessionLog.Folder, HostService.Build, () => HostedClock.Now), saveDisk: disk);
        }

        // ------------------------------------------------------------------ what a screen shows

        public LinkState State { get { lock (_gate) return Now(); } }

        LinkState Now()
        {
            if (_seat.Participant != null)
            {
                if (!_seat.Connected) return _seat.Entered ? LinkState.Paused : LinkState.Reaching;
                if (_seat.State == "connected") return _seat.Entering ? LinkState.Entering : LinkState.Lobby;
                return _seat.State == "active" ? LinkState.Playing : LinkState.Paused;
            }
            if (_aim == null) return LinkState.Idle;
            if (_nextAt != null && _waits) return LinkState.Waiting;
            if (_now?.Knock == null || !_now.Knock.Greeted) return _aim.Way == Way.Code && _trouble != null ? LinkState.WantsCode : LinkState.Reaching;
            if (_now.Knock.Asked) return LinkState.Proving;
            return _aim.Way == Way.Code ? LinkState.WantsCode : LinkState.WantsYes;
        }

        /// <summary>What went wrong, or keeps the wearer from going on just now, or null.</summary>
        public Trouble Trouble { get { lock (_gate) return _trouble ?? (_seat.Connected && _seat.State != "active" ? Trouble.Of(_seat.No) : null); } }

        /// <summary>What the Mac calls itself. It is shown on both screens, and proves nothing.</summary>
        public string Alias { get { lock (_gate) return _alias; } }

        /// <summary>The four letters by which the Mac's screen names this headset.</summary>
        public string Label => _me.Label;

        /// <summary>Until something goes on, or the seat is lost. Null while nothing is counted.</summary>
        public double? SecondsLeft
        {
            get
            {
                lock (_gate)
                    return (_seat.Participant != null ? _seat.Until : _waits ? _nextAt : null) is double until ? Math.Max(0.0, until - _clock()) : (double?)null;
            }
        }

        /// <summary>The Mac's world goes on, as far as can be told from here. If not, nothing that is shown moves.</summary>
        public bool WorldGoes { get { lock (_gate) return _seat.Goes; } }

        /// <summary>Those that this headset may come back to without a code, the last one first.</summary>
        public IReadOnlyList<KnownMac> Known => _keep.Macs;

        /// <summary>The computers on this network, as long as `Search` wants them.</summary>
        public Nearby Nearby { get; }

        /// <summary>What it is all carried by, and why it is not the first choice.</summary>
        public (CarrierKind By, string Why) Carrier { get { lock (_gate) return (_by, _byWhy); } }

        // ------------------------------------------------------------------ what the wearer does

        /// <summary>One from the list. If it is a Mac that is known it is joined, and else it wants the code that it shows.</summary>
        public void Choose(FoundMac mac)
        {
            KnownMac known = _keep.Macs.FirstOrDefault(each => each.Alias == mac.Alias) ?? _keep.Macs.FirstOrDefault(each => each.Address == mac.Address && each.Port == mac.Port);
            Goes(known != null
                ? new Aim { Way = Way.Device, Alias = mac.Alias, Address = mac.Address, Port = mac.Port, Pin = known.Host, Device = known.Device, Secret = known.Secret }
                : new Aim { Way = Way.Code, Alias = mac.Alias, Address = mac.Address, Port = mac.Port });
        }

        /// <summary>One that is known, where it was last or where it is found now.</summary>
        public void Join(KnownMac mac)
        {
            FoundMac there = Nearby?.Macs.FirstOrDefault(each => each.Alias == mac.Alias);
            Goes(new Aim { Way = Way.Device, Alias = mac.Alias, Address = there?.Address ?? mac.Address, Port = there?.Port ?? mac.Port, Pin = mac.Host, Device = mac.Device, Secret = mac.Secret });
        }

        /// <summary>What a camera has read. The same text in the next pictures is one attempt; false says that it is no code of ours.</summary>
        public bool Scan(string text)
        {
            QrText qr = QrText.Of(text);
            lock (_gate)
            {
                bool same = text == _scanned && _clock() - _scannedAt < Sight;
                if (same) _scannedAt = _clock();
                if (_seat.Participant != null || same) return qr != null;
                if (qr == null)
                {
                    if (_aim == null) _trouble = Trouble.Of("bad_qr");
                    return false;
                }
            }
            Goes(new Aim { Way = Way.Qr, Address = qr.Address, Port = qr.Port, Pin = qr.Host, Proof = qr.Proof });
            lock (_gate) (_scanned, _scannedAt) = (text, _clock());
            return true;
        }

        /// <summary>Yes, it is that Mac: `LinkState.WantsYes`.</summary>
        public void Confirm()
        {
            lock (_gate)
            {
                if (_aim == null || _aim.Way != Way.Qr) return;
                _confirmed = true;
                Shows(_now);
            }
            _wake.Set();
        }

        /// <summary>The six digits that the Mac shows. False: those are none.</summary>
        public bool Type(string code)
        {
            if (code == null || !Regex.IsMatch(code, @"\A[0-9]{6}\z")) return false;
            lock (_gate)
            {
                if (_aim == null || _aim.Way != Way.Code || _seat.Participant != null) return false;
                _typed = code;
                _trouble = null;
                Shows(_now);
            }
            _wake.Set();
            return true;
        }

        /// <summary>The Mac is another one than it was, or doesn't know us any more, and the wearer wants it all the same: with its code, as one that was never seen.</summary>
        public void PairAnew()
        {
            Aim aim;
            lock (_gate) aim = _last;
            if (aim != null) Goes(new Aim { Way = Way.Code, Alias = aim.Alias, Address = aim.Address, Port = aim.Port });
        }

        /// <summary>The same once more, after something went wrong.</summary>
        public void Again()
        {
            Aim aim;
            lock (_gate) aim = _last;
            if (aim != null) Goes(aim);
        }

        /// <summary>Into the world, from the lobby. It goes as soon as the headset is worn and knows where it is.</summary>
        public void Enter() { lock (_gate) _seat.Enter(); }

        /// <summary>Back to the wearer's own place, from wherever this is.</summary>
        public void Leave()
        {
            lock (_gate)
            {
                if (_seat.Connected)
                {
                    if (_leavingSince == null) _leavingSince = _clock();
                    _seat.Leave();
                }
                else Stops(null);
            }
            _wake.Set();
        }

        /// <summary>From now on this headset may come here without a code. `Remembered` says what became of it.</summary>
        public void Remember()
        {
            lock (_gate)
            {
                _wantsKept = true;
                _seat.Remember();
            }
        }

        /// <summary>Whether the Mac that we are with is among those of `Known`; null as long as that was asked and is not known yet.</summary>
        public bool? Remembered { get { lock (_gate) return _wantsKept ? null : (bool?)(_seat.Participant != null && _aim?.Pin != null && _keep.Macs.Any(each => Crypto.Same(each.Host, _aim.Pin))); } }

        /// <summary>It is not known any more: here at once, and there too if we are with it.</summary>
        public void Forget(KnownMac mac)
        {
            lock (_gate)
            {
                _later.Enqueue(() => _keep.Forget(mac.Host));
                if (_seat.Connected && Crypto.Same(_aim?.Pin, mac.Host)) _seat.Forget();
            }
            _wake.Set();
        }

        /// <summary>Something that the wearer does once in the Mac's world. Null: not just now, and nothing has been said.</summary>
        public HostedAct Act(string what, Dictionary<string, object> fields)
        {
            HostedAct act;
            lock (_gate) act = _seat.Act(what, fields, _clock());
            if (act != null) _wake.Set();
            return act;
        }

        /// <summary>Private progress and responses arrive on the same thread as the replica.</summary>
        public event Action<WishNotice> WishChanged;
        /// <summary>Save and bring-world outcomes arrive on the main thread.</summary>
        public event Action<string, string> SaveChanged;

        /// <summary>The newest save of the game with this Mac, also after it is over; null if none of it is safe.</summary>
        public ReturnPoint ReturnPoint { get { lock (_gate) return _seat.Saves.Here; } }
        /// <summary>The newest from any Mac, also from before the app was closed.</summary>
        public ReturnPoint LastFromAMac { get { lock (_gate) return _seat.Saves.Point; } }
        public DateTime? LastSavedUtc { get { lock (_gate) return _seat.Saves.LastSavedUtc; } }
        public string SaveError { get { lock (_gate) return _seat.Saves.LastError; } }
        public bool SavingNow { get { lock (_gate) return _seat.Saves.HasPending; } }
        public bool Workshop { get { lock (_gate) return _seat.Workshop; } }
        public bool Ending { get { lock (_gate) return _seat.Connected && _seat.State == "ending"; } }
        public (long? SafeG, long? SafeRev, long? LastG, long? LastRev, bool Unsaved)? LastEnd { get { lock (_gate) return _seat.LastEnd ?? _lastEnd; } }

        public IReadOnlyList<(string Path, string Name)> ListSoloSaves() => _saveDisk != null ? _saveDisk.ListNamed() : Array.Empty<(string, string)>();
        /// <summary>Its file, or null if that is not there any more.</summary>
        public string PathOf(ReturnPoint point)
        {
            string path = point != null && _saveDisk != null ? _saveDisk.PathOf(point.File) : null;
            return path != null && (File.Exists(path) || File.Exists(path + ".bak")) ? path : null;
        }

        public string SaveWorld(string name, bool overwrite = false)
        {
            string id;
            lock (_gate) id = _seat.Saves.Save(name, over: overwrite);
            if (id != null) _wake.Set();
            return id;
        }

        public string BringWorld(string name)
        {
            string id;
            lock (_gate)
            {
                id = _seat.Saves.Bring(name);
                _seat.PumpSaves();
            }
            if (id != null) _wake.Set();
            return id;
        }

        public string Wish(string text, string to = null, string preferences = null)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > 600) return null;
            byte[] json = System.Text.Encoding.UTF8.GetBytes(MiniJson.Serialize(new Dictionary<string, object> { ["text"] = text }));
            if (json.Length > 4096) return null;
            return Wish(json, "application/json", to, preferences);
        }

        public string Wish(byte[] wav, string to = null, string preferences = null)
        {
            if (wav == null || wav.Length < 44 || wav.Length > 960044) return null;
            string check;
            lock (_gate) check = !_seat.Can("check-v1") ? null : _checks ? "always" : "unsure";
            return Wish((byte[])wav.Clone(), "audio/wav", to, preferences, check);
        }

        string Wish(byte[] body, string type, string to, string preferences, string check = null)
        {
            if (!HeaderText(to) || !HeaderText(preferences)) return null;
            return Wishes(request => _seat.Wishes.Add(request, body, type, to, preferences, check));
        }

        /// <summary>One more wish, if it is taken: its name, or null.</summary>
        string Wishes(Func<string, bool> taken)
        {
            string request = Guid.NewGuid().ToString("N").Substring(0, 16);
            lock (_gate)
            {
                if (_leavingSince != null || !taken(request)) return null;
                _seat.NoteRequest("asked", request);
            }
            _wake.Set();
            return request;
        }

        // What was heard is shown before it is built (#185): always, if they want it so, and else when the recogniser is unsure of it.

        bool _checks;

        /// <summary>The Mac can show what it heard first. An older one can't, and then there is no switch for it.</summary>
        public bool CanCheck { get { lock (_gate) return _seat.Can("check-v1"); } }

        /// <summary>"Check my words first". This headset keeps it, for every Mac; it holds from what is said next.</summary>
        public bool ChecksWords
        {
            get { lock (_gate) return _checks; }
            set
            {
                lock (_gate)
                {
                    _checks = value;
                    _later.Enqueue(() => _keep.Checks(value));
                }
                _wake.Set();
            }
        }

        /// <summary>What waits for their yes, or null. Another world, a line that was lost or ten minutes put an end to it, which is told as of a wish that failed.</summary>
        public HostedDraft Draft { get { lock (_gate) return _seat.Wishes.Draft; } }

        /// <summary>Yes: it is built as it was shown, once. The name of the new wish; or null, and then it still waits.</summary>
        public string Build(HostedDraft draft) => Wishes(request => _seat.Wishes.Build(draft.Request, request));

        /// <summary>No, or it is said again.</summary>
        public void LetGo(HostedDraft draft) { lock (_gate) _seat.Wishes.LetGo(draft.Request); }

        // Trying the microphone (#186): what the Mac makes out of a recording, and no more. It is a wish whose words are only shown (docs/hosted-play.md, "Words
        // that are shown first"), so nothing is built and nobody is asked for anything. It has no part in the order of the others and is sent once: if the line breaks
        // it is gone, and so it is when nobody waits for it any more.

        readonly HashSet<string> _tried = new HashSet<string>();

        /// <summary>The Mac can be asked just now what it hears.</summary>
        public bool CanTry { get { lock (_gate) return _leavingSince == null && _seat.State == "active" && _seat.Can("check-v1"); } }

        /// <summary>What becomes of that, on the main thread. None of it comes to `WishChanged`.</summary>
        public event Action<WishNotice> Tried;

        /// <summary>Gives the name of that request, or null: not just now.</summary>
        public string Try(byte[] wav)
        {
            if (wav == null || !CanTry) return null;
            var wish = new HostedWishes.Upload { Request = Guid.NewGuid().ToString("N").Substring(0, 16), ContentType = "audio/wav", Body = wav, Check = "always" };
            Attempt attempt;
            lock (_gate)
            {
                attempt = _now;
                (wish.Participant, wish.Pass) = (_seat.Participant, _seat.Pass);
                _tried.Add(wish.Request);
            }
            Tries(attempt, wish);
            return wish.Request;
        }

        async void Tries(Attempt attempt, HostedWishes.Upload wish)
        {
            int status = 0;
            Dictionary<string, object> answer = null;
            try
            {
                var response = await Task.Run(() => attempt.Carrier.Post(wish)).ConfigureAwait(false);
                status = response.Status;
                if (response.Body != null) answer = MiniJson.ParseObject(System.Text.Encoding.UTF8.GetString(response.Body));
            }
            catch (Exception e) { SessionLog.Write("hosted", "what", "try_not_answered", "type", Kinds(e)); }
            // (what becomes of one that was taken is told as of every wish)
            WishNotice notice = status == 200 ? new WishNotice { Request = wish.Request, State = "heard" }
                : new WishNotice { Request = wish.Request, State = "failed", Code = answer.Text("code") ?? "broke_off", Message = answer.Text("message"), MayHaveCost = false };
            _main.Enqueue(() => Tried?.Invoke(notice));
        }

        /// <summary>Nobody waits for that one any more.</summary>
        public void Drop(string request)
        {
            lock (_gate) if (_seat.Connected) _seat.Wishes.Orders.Enqueue(new Dictionary<string, object> { ["k"] = "stop", ["request"] = request });
            _wake.Set();
        }

        public bool ResearchEnabled { get { lock (_gate) return _seat.ResearchEnabled; } }
        public long ResearchVersion { get { lock (_gate) return _seat.ResearchVersion; } }
        public bool? ResearchDeleted { get { lock (_gate) return _seat.ResearchDeleted; } }
        public bool WatchEnabled { get { lock (_gate) return _seat.WatchEnabled; } }
        public bool HelpEnabled { get { lock (_gate) return _seat.HelpEnabled; } }
        public bool MischiefEnabled { get { lock (_gate) return _seat.MischiefEnabled; } }
        public bool RoverEnabled { get { lock (_gate) return _seat.RoverEnabled; } }
        public long WatchVersion { get { lock (_gate) return _seat.WatchVersion; } }
        public string WatchLabel
        {
            get
            {
                lock (_gate)
                {
                    if (!_seat.WatchEnabled) return null;
                    string more = (_seat.HelpEnabled ? " + HELP" : "") + (_seat.MischiefEnabled ? " + MISCHIEF" : "") + (_seat.RoverEnabled ? " + ROVER" : "");
                    return more.Length > 0 ? "MAC WATCH" + more : "MAC WATCHING";
                }
            }
        }
        public string LastRequestId { get { lock (_gate) return _seat.LastRequestId; } }
        public long ShownRevision { get { lock (_gate) return _seat.Has.Rev; } }

        public void SetResearch(bool enabled)
        {
            lock (_gate) _seat.SetResearch(enabled);
            _wake.Set();
        }

        public void DeleteResearch()
        {
            lock (_gate) _seat.DeleteResearch();
            _wake.Set();
        }

        public void SetWatch(bool watch, bool help = false, bool mischief = false, bool rover = false)
        {
            lock (_gate) _seat.SetWatch(watch, help, mischief, rover);
            _wake.Set();
        }

        public void ReturnToHostOnly() => SetWatch(false, false, false);

        /// <summary>What the friend at the Mac sends to be seen, on the main thread: one, and how many seconds ago it began; the id of one that is over; or neither, and then all are.</summary>
        public event Action<Effect, float, string> Sent;
        /// <summary>The rover that they have set down; null when there is none any more.</summary>
        public event Action<Rover.Call> Rover;

        public void Dismiss()
        {
            lock (_gate) _seat.Dismiss();
            _wake.Set();
        }

        public void NoteFirstShown(string requestId, long g, long rev)
        {
            lock (_gate) _seat.NoteFirstShown(requestId, g, rev);
        }

        /// <summary>Submits a feedback marker (zero turns, zero world changes, idempotent by event_id) (#308).</summary>
        public void SendFeedback(string category, int? rating, string note, Action<bool, string> done = null)
        {
            Attempt attempt;
            string pass, requestId;
            long rev;
            lock (_gate)
            {
                attempt = _now;
                pass = _seat.Pass;
                requestId = _seat.LastRequestId;
                rev = _seat.Has.Rev;
            }
            if (attempt?.Carrier == null || string.IsNullOrEmpty(pass)) { done?.Invoke(false, "Not connected to a Mac."); return; }
            string eventId = Crypto.Hex(Crypto.Random(8));
            var body = new Dictionary<string, object>
            {
                ["event_id"] = eventId, ["marker_id"] = eventId, ["category"] = category,
                ["revision"] = (double)rev
            };
            if (rating.HasValue) body["rating"] = (double)rating.Value;
            if (!string.IsNullOrWhiteSpace(note)) body["note"] = note.Trim();
            if (requestId != null) body["request_id"] = requestId;
            byte[] encoded = System.Text.Encoding.UTF8.GetBytes(MiniJson.Serialize(body));
            Task.Run(async () =>
            {
                try
                {
                    var response = await attempt.Carrier.PostFeedback(pass, encoded).ConfigureAwait(false);
                    bool ok = response.Status >= 200 && response.Status < 300;
                    string msg = ok ? "Feedback recorded." : MiniJson.ParseObject(response.Body != null ? System.Text.Encoding.UTF8.GetString(response.Body) : "").Text("message") ?? "Could not record feedback.";
                    _main.Enqueue(() => done?.Invoke(ok, msg));
                }
                catch (Exception) { _main.Enqueue(() => done?.Invoke(false, "Could not send feedback just now.")); }
            });
        }

        /// <summary>Local-only Whisper dictation for feedback notes. Never persists audio and never calls a model (#308).</summary>
        public void DictateFeedback(byte[] wav, Action<string, string> done)
        {
            Attempt attempt;
            string pass;
            lock (_gate) { attempt = _now; pass = _seat.Pass; }
            if (attempt?.Carrier == null || string.IsNullOrEmpty(pass) || wav == null || wav.Length < 44)
            {
                done?.Invoke(null, "Local speech recognition is not available right now.");
                return;
            }
            byte[] copy = (byte[])wav.Clone();
            Task.Run(async () =>
            {
                try
                {
                    var response = await attempt.Carrier.TranscribeFeedback(pass, copy).ConfigureAwait(false);
                    Dictionary<string, object> parsed = response.Body != null ? MiniJson.ParseObject(System.Text.Encoding.UTF8.GetString(response.Body)) : null;
                    if (response.Status == 200) _main.Enqueue(() => done?.Invoke(parsed.Text("text") ?? "", null));
                    else _main.Enqueue(() => done?.Invoke(null, parsed.Text("message") ?? "Speech recognition is not ready on the Mac."));
                }
                catch (Exception) { _main.Enqueue(() => done?.Invoke(null, "Could not reach speech recognition on the Mac.")); }
            });
        }

        const int MostVoice = 4_194_304;
        static readonly Regex Voiced = new Regex(@"/v1/audio/[0-9a-f]{32}\.(?:mp3|wav)\z");

        /// <summary>Asks the Mac for the voice of a line that was heard here: `done` gets where it is to be had, or null where nothing can speak, or not just now.</summary>
        public void Voice(string text, string voice, Action<string> done)
        {
            var said = new Dictionary<string, object> { ["text"] = text };
            if (!string.IsNullOrEmpty(voice)) said["voice"] = voice;
            byte[] line = System.Text.Encoding.UTF8.GetBytes(MiniJson.Serialize(said));
            Asks(async (carrier, pass) =>
            {
                (int status, byte[] body) = await carrier.Speak(pass, line).ConfigureAwait(false);
                return status == 200 && body != null ? MiniJson.ParseObject(System.Text.Encoding.UTF8.GetString(body)).Text("audio") : null;
            }, done);
        }

        /// <summary>What is to be heard there, or null. Of the address only the end counts: it is asked for at this Mac, and nowhere else.</summary>
        public void Sound(string url, Action<byte[]> done)
        {
            Match name = Voiced.Match(url ?? "");
            if (name.Success) Asks((carrier, pass) => carrier.Fetch(name.Value, pass, MostVoice), done);
            else done(null);
        }

        /// <summary>Something that is asked of the Mac beside the game, and that nothing hangs on: `done` gets null when it can't be had.</summary>
        void Asks<T>(Func<ICarrier, string, Task<T>> what, Action<T> done) where T : class
        {
            Attempt attempt;
            string pass;
            lock (_gate) { attempt = _now; pass = _seat.Pass; }
            if (attempt?.Carrier == null || string.IsNullOrEmpty(pass)) { done(null); return; }
            Task.Run(async () =>
            {
                T got = null;
                try { got = await what(attempt.Carrier, pass).ConfigureAwait(false); }
                catch (Exception) { }
                _main.Enqueue(() => done(got));
            });
        }

        public string StartWorkshop()
        {
            string request = Guid.NewGuid().ToString("N").Substring(0, 16);
            lock (_gate)
            {
                if (_leavingSince != null || !_seat.Wishes.AddWorkshop(request)) return null;
                _seat.NoteRequest("asked", request);
            }
            _wake.Set();
            return request;
        }

        static bool HeaderText(string text) => text == null || text.Length <= 4096 && text.All(c => c >= 32 && c <= 126);

        public void StopWishes()
        {
            lock (_gate) if (_seat.Participant != null) _seat.Wishes.Stop();
            _wake.Set();
        }

        /// <summary>What a turn of the wearer's has come to: `asked`, `first_shown`, `usable`, `saved` and what they have to say, for the trace.</summary>
        public void Note(string what, params object[] details) { lock (_gate) _seat.Note(what, null, details); }

        // ------------------------------------------------------------------ the main thread

        HostedSnapshot _building;
        HostedMotion _motion = new HostedMotion();
        double _tickedAt = double.NaN;
        int _frames, _slow;

        /// <summary>
        /// Once a frame: how the wearer is now, and what has come goes to the replica. Also when the app goes to the back or the headset is taken off, with a wearer
        /// that is not `Ready`, because after that there may be no frame for a while.
        /// </summary>
        public void Tick(in Wearer wearer)
        {
            double began = _clock();
            lock (_gate)
            {
                _seat.Is(wearer, began);
                _frames++;
                if (began - _tickedAt > Slow) _slow++;
                _tickedAt = began;
            }
            while (_main.TryDequeue(out Action does)) does();
            while (_saveNotices.TryDequeue(out var note)) SaveChanged?.Invoke(note.Name, note.Code);
            while (_building == null)
            {
                object told;
                lock (_gate)
                    told = _seat.Told.Count > 0 ? _seat.Told.Dequeue()
                        : _seat.Wishes.Notices.Count > 0 ? _seat.Wishes.Notices.Dequeue() : null;
                if (told == null) break;
                Hands(told);
                if (_clock() - began > Frame) break;            // the rest in the next one. One is always done
            }
            while (true)
            {
                Effect effect = null;
                string over;
                float late = 0f;
                lock (_gate)
                {
                    if (_seat.Sent.Count == 0) break;
                    (effect, over) = _seat.Sent.Dequeue();
                    if (effect != null) late = _seat.Behind(effect, _clock());
                }
                Sent?.Invoke(effect, late, over);
            }
            while (true)
            {
                Rover.Call rover;
                lock (_gate)
                {
                    if (_seat.Rovers.Count == 0) break;
                    rover = _seat.Rovers.Dequeue();
                }
                Rover?.Invoke(rover);
            }
            if (_building != null) return;
            bool moves;
            lock (_gate) moves = _seat.Moves(ref _motion);
            if (moves) _replica.Moves(_motion);
        }

        void Hands(object told)
        {
            switch (told)
            {
                case HostedCommit commit:
                    _replica.Commit(commit);
                    lock (_gate) _seat.Shows(commit, _clock());
                    break;
                case HostedAct act:
                    _replica.Came(act);
                    break;
                case WishNotice wish:
                    (_tried.Contains(wish.Request) ? Tried : WishChanged)?.Invoke(wish);
                    break;
                case HostedSnapshot whole:
                    _building = whole;
                    _replica.Whole(whole, good =>
                    {
                        if (_building != whole) return;
                        _building = null;
                        lock (_gate) _seat.Stands(whole, good, _clock());
                        _wake.Set();
                    });
                    break;
                default:
                    _replica.Gone();
                    break;
            }
        }

        // ------------------------------------------------------------------ setting out, and giving up

        Aim _last;
        bool _waits;            // with that many seconds on the screen

        void Goes(Aim aim)
        {
            lock (_gate)
            {
                if (_seat.Participant != null) return;          // first the wearer leaves
                Drops(_now);
                _aim = _last = aim;
                _alias = aim.Alias;
                _macBuild = _typed = _scanned = null;
                _trouble = null;
                _confirmed = _spends = _once = _waits = _wantsKept = false;
                _lastEnd = null;
                _tries = _cuts = _doubts = 0;
                _nextAt = _clock();
            }
            _wake.Set();
        }

        /// <summary>It is over, by the wearer's will or because of that.</summary>
        void Stops(Trouble because)
        {
            Drops(_now);
            _seat.Ends();
            Nearby?.Search(this, false);
            _aim = null;
            _trouble = because;
            _typed = null;
            _nextAt = _leavingSince = null;
            _waits = _wantsKept = false;
        }

        void Drops(Attempt attempt)
        {
            if (attempt == null) return;
            if (_now == attempt) _now = null;
            _later.Enqueue(() =>
            {
                attempt.Reach.Stop();
                attempt.Carrier?.Close();
            });
        }

        // ------------------------------------------------------------------ the thread

        void Run()
        {
            bool? works = null;
            double last = _clock(), sampled = last, late = 0.0;
            while (true)
            {
                double now = _clock();
                bool busy;
                lock (_gate)
                {
                    if (_over) break;
                    busy = _now != null;
                    late = Math.Max(late, now - last - 0.02);
                    last = now;
                    if (_nextAt is double at && now >= at)
                    {
                        _nextAt = null;
                        _waits = false;
                        if (works == null) works = Crypto.Works();
                        if (works.Value) Begins(now);
                        else Stops(Trouble.Of("no_crypto"));
                    }
                    Looks(now);
                    if (now - sampled >= 1.0)
                    {
                        _seat.Sample(_frames, _slow, 1000.0 * late);
                        if (_seat.Connected) _trace?.TellLost(0);
                        _trace?.Tick();
                        _frames = _slow = 0;
                        late = 0.0;
                        sampled = now;
                    }
                }
                Does();
                _wake.WaitOne(busy ? 10 : 50);
            }
            Does();
        }

        /// <summary>What may take a while, with nobody waiting for it.</summary>
        void Does()
        {
            while (true)
            {
                Action does;
                lock (_gate)
                {
                    if (_later.Count == 0) return;
                    does = _later.Dequeue();
                }
                try { does(); }
                catch (Exception e) { SessionLog.Write("hosted", "what", "failed", "type", Kinds(e)); }
            }
        }

        /// <summary>The app is put away, and may be ended there without a word.</summary>
        public void Away() => _trace?.Away();

        public void Dispose()
        {
            lock (_gate)
            {
                if (_over) return;
                Drops(_now);
                _over = true;
            }
            _wake.Set();
            Nearby?.Dispose();
            _trace?.Dispose();
        }

        /// <summary>Everything that has a time.</summary>
        void Looks(double now)
        {
            Attempt attempt = _now;
            if (attempt == null) return;
            if (!attempt.Seated)
            {
                Stage stage = attempt.Reach.Stage;
                if (stage != Stage.Reaching && attempt.Stage == Stage.Reaching) attempt.Since = now;           // it stands, and now it has to speak
                attempt.Stage = stage;
                if (attempt.Knock == null || !attempt.Knock.Greeted)
                {
                    if (now - attempt.Since >= (stage == Stage.Reaching ? Reaches : Greets)) Failed(attempt, new CarrierFailure(stage == Stage.Reaching ? "unreachable" : "cut_off"));
                }
                else if (attempt.Knock.Asked && now - attempt.Asked >= Answers) Failed(attempt, new CarrierFailure("cut_off"));
                else Sends(attempt, now);
                return;
            }
            _seat.Look(now);
            if (_seat.Silent) { Breaks(attempt, null, now); return; }
            if (_leavingSince is double since && now - since >= (_seat.State == "ending" ? LeavesEnding : Leaves)) { Stops(null); return; }
            if (now - _seatedAt >= Healthy)
            {
                _once = false;
                _tries = 0;
            }
            if (_wantsKept && !_keeping && _seat.Remembered is bool kept)
            {
                if (_keeping = kept) Keeps();
                else
                {
                    _wantsKept = false;
                    _trouble = Trouble.Of("not_saved");
                }
            }
            if (_seat.ToFetch != null)
            {
                Seat.Announced what = _seat.ToFetch;
                _seat.ToFetch = null;
                Fetches(attempt, what, _seat.Pass);
            }
            _seat.PumpSaves();
            while (_seat.Saves.Notices.Count > 0) _saveNotices.Enqueue(_seat.Saves.Notices.Dequeue());
            if (_seat.ToFetchSave != null)
            {
                HostedShelf.Announced save = _seat.ToFetchSave;
                _seat.ToFetchSave = null;
                FetchesSave(attempt, save, _seat.Pass);
            }
            if (_seat.ToPostSave != null)
            {
                HostedShelf.Upload up = _seat.ToPostSave;
                _seat.ToPostSave = null;
                PostsSave(attempt, up);
            }
            Sends(attempt, now);
            if (_leavingSince == null && _seat.Wishes.Next(now) is HostedWishes.Upload wish) SendsWish(attempt, wish);
        }

        void Keeps()
        {
            var mac = new KnownMac { Host = _aim.Pin, Alias = _aim.Alias, Address = _aim.Address, Port = _aim.Port, Device = _aim.Device, Secret = _aim.Secret };
            _later.Enqueue(() =>
            {
                bool done = _keep.Keep(mac);
                lock (_gate)
                {
                    if (_wantsKept && !done) _trouble = Trouble.Of("cannot_keep");
                    _wantsKept = _keeping = false;
                }
            });
        }

        // ------------------------------------------------------------------ one connection

        void Begins(double now)
        {
            if (_aim == null) return;
            string hello = _me.Hello();
            var attempt = new Attempt { By = _by, Since = now, Reach = new Reach(_aim.Address, _aim.Port, _aim.Pin, hello) { Before = _aim.Shown } };
            _now = attempt;
            byte[] pin = _aim.Pin;
            _later.Enqueue(() => Talks(attempt, hello, pin));
        }

        Task<ICarrier> Open(CarrierKind by, Reach reach) => by == CarrierKind.WebSocket ? WebSocketCarrier.Open(reach) : SpareCarrier.Open(reach, _main.Enqueue);

        /// <summary>From the first byte to the last that comes.</summary>
        async void Talks(Attempt attempt, string hello, byte[] pin)
        {
            Exception end = null;
            try
            {
                ICarrier carrier = await _open(attempt.By, attempt.Reach).ConfigureAwait(false);
                lock (_gate)
                {
                    attempt.Carrier = carrier;
                    if (_now != attempt) { carrier.Close(); return; }
                    // once more here, where it is about to be believed: whatever the carrier has looked at, this Mac and no other
                    if (attempt.Reach.Another || attempt.Reach.Shown == null) throw new CarrierFailure("another_mac");
                    _aim.Shown = attempt.Reach.Shown;
                    _doubts = 0;
                    attempt.Knock = new Knock(hello, attempt.Reach.Shown, pin);
                }
                while (true)
                {
                    Carried came = await carrier.Receive().ConfigureAwait(false);
                    if (came.Over) break;
                    bool seated = attempt.Seated;
                    Dictionary<string, object> said = seated && came.Text != null ? Wire.Read(came.Text) : null;
                    lock (_gate)
                    {
                        if (_now != attempt) return;
                        Comes(attempt, came, said);
                    }
                    _wake.Set();
                }
            }
            catch (Exception e) { end = e; }
            lock (_gate) { if (_now == attempt) Broke(attempt, end); }
            _wake.Set();
        }

        void Comes(Attempt attempt, Carried came, Dictionary<string, object> said)
        {
            double now = _clock();
            if (attempt.Seated)
            {
                if (said != null) _seat.Hears(said, came.Length, now);
                else _seat.Hears(came.Data, came.Length, now);
                if (_seat.Bye != null) Breaks(attempt, _seat.Bye, now);
                return;
            }
            Knock knock = attempt.Knock;
            bool greeted = knock.Greeted;
            attempt.Asked = now;
            knock.Hears(came.Text ?? throw new WireFault("not_understood"));
            if (knock.Bye != null) TurnedAway(attempt, knock.Bye, now);
            else if (knock.Admitted != null) LetIn(attempt, knock.Admitted, now);
            else if (!greeted) Greeted(attempt);
        }

        async void Sends(Attempt attempt, double now)
        {
            if (attempt.Sending || attempt.Carrier == null) return;
            var said = new List<object>();
            if (!attempt.Seated) while (attempt.Knock.Out.Count > 0) said.Add(attempt.Knock.Out.Dequeue());
            else while (said.Count < 32 && _seat.Next(now) is object next) said.Add(next);
            if (said.Count == 0) return;
            attempt.Sending = true;
            Exception end = null;
            try { await Task.Run(() => attempt.Carrier.Send(said)).ConfigureAwait(false); }
            catch (Exception e) { end = e; }
            lock (_gate)
            {
                attempt.Sending = false;
                if (end != null && _now == attempt && attempt.Seated) Breaks(attempt, null, _clock());          // before that the reader finds out, and knows why
            }
            _wake.Set();
        }

        async void Fetches(Attempt attempt, Seat.Announced what, string pass)
        {
            byte[] data = null;
            string sha256 = null;
            try
            {
                data = await Task.Run(() => attempt.Carrier.Fetch("/v1/hosted/snapshot/" + what.Id, pass, what.Bytes)).ConfigureAwait(false);
                if (data != null) sha256 = Crypto.Hex(Crypto.Sha256(data));
            }
            catch (Exception e) { SessionLog.Write("hosted", "what", "not_fetched", "type", Kinds(e)); }
            lock (_gate) { if (_now == attempt) _seat.Fetched(what, data, sha256, _clock()); }
            _wake.Set();
        }

        async void SendsWish(Attempt attempt, HostedWishes.Upload wish)
        {
            int status = 0;
            Dictionary<string, object> answer = null;
            try
            {
                var response = await Task.Run(() => attempt.Carrier.Post(wish)).ConfigureAwait(false);
                status = response.Status;
                if (response.Body != null) answer = MiniJson.ParseObject(System.Text.Encoding.UTF8.GetString(response.Body));
            }
            catch (Exception e) { SessionLog.Write("hosted", "what", "wish_not_answered", "type", Kinds(e)); }
            lock (_gate) { if (_now == attempt) _seat.Wishes.Answer(wish, status, answer); }
            _wake.Set();
        }

        async void FetchesSave(Attempt attempt, HostedShelf.Announced what, string pass)
        {
            byte[] data = null;
            string sha256 = null;
            try
            {
                data = await Task.Run(() => attempt.Carrier.Fetch("/v1/hosted/snapshot/" + what.Snapshot, pass, what.Bytes)).ConfigureAwait(false);
                if (data != null) sha256 = Crypto.Hex(Crypto.Sha256(data));
            }
            catch (Exception e) { SessionLog.Write("hosted", "what", "save_not_fetched", "type", Kinds(e)); }
            HostedShelf.Writing file;
            lock (_gate)
            {
                if (_now != attempt) return;
                file = _seat.Saves.Arrived(what.Id, data, sha256);
            }
            // (the picture waits for that lock in every frame, and the disk of a headset takes many of them)
            if (file != null) await Task.Run(() => _seat.Saves.Write(file)).ConfigureAwait(false);
            lock (_gate)
            {
                if (file != null) _seat.Saves.Written(file);
                while (_seat.Saves.Notices.Count > 0) _saveNotices.Enqueue(_seat.Saves.Notices.Dequeue());
                _seat.PumpSaves();
            }
            _wake.Set();
        }

        async void PostsSave(Attempt attempt, HostedShelf.Upload save)
        {
            int status = 0;
            Dictionary<string, object> answer = null;
            try
            {
                var response = await Task.Run(() => attempt.Carrier.PostSave(save)).ConfigureAwait(false);
                status = response.Status;
                if (response.Body != null) answer = MiniJson.ParseObject(System.Text.Encoding.UTF8.GetString(response.Body));
            }
            catch (Exception e) { SessionLog.Write("hosted", "what", "save_not_answered", "type", Kinds(e)); }
            lock (_gate)
            {
                if (_now != attempt) return;
                _seat.Saves.BringAnswered(save.Id, status, answer);
                while (_seat.Saves.Notices.Count > 0) _saveNotices.Enqueue(_seat.Saves.Notices.Dequeue());
                _seat.PumpSaves();
            }
            _wake.Set();
        }

        // ------------------------------------------------------------------ at the door

        /// <summary>It has said hello, so what carries that works.</summary>
        void Greeted(Attempt attempt)
        {
            _alias = _aim.Alias = attempt.Knock.Alias.Length > 0 ? attempt.Knock.Alias : _aim.Alias;
            _macBuild = attempt.Knock.Build;
            _cuts = 0;
            if (attempt.By == CarrierKind.WebSocket) _worked = true;
            if (_keep.Carrier != _by || _keep.CarrierWhy != _byWhy)
            {
                // a reason that lies in this build stays. One that may have been the network's is good for this time only
                CarrierKind by = _by == CarrierKind.Spare && _byWhy == "cut_off" ? CarrierKind.WebSocket : _by;
                string why = by == _by ? _byWhy : null;
                _later.Enqueue(() => _keep.Talks(by, why));
            }
            Shows(attempt);
        }

        /// <summary>Who we are, as soon as the Mac listens and the wearer has done what is theirs.</summary>
        void Shows(Attempt attempt)
        {
            if (attempt?.Knock == null || attempt != _now || !attempt.Knock.Greeted || attempt.Knock.Asked) return;
            Knock knock = attempt.Knock;
            attempt.Asked = _clock();
            if (_aim.Way == Way.Device) knock.ByDevice(_aim.Device, _aim.Secret);
            else if (_aim.Way == Way.Qr) { if (_confirmed) knock.ByProof(_aim.Proof); }
            else if (_spends)
            {
                _spends = false;
                knock.Spent();
            }
            else if (_typed != null)
            {
                string code = _typed;
                _typed = null;
                if (!_used.Add(code)) knock.Spent();            // some of it may be known to somebody by now
                else
                {
                    _going = code;
                    knock.ByCode(code);
                }
            }
        }

        string _going;          // the code of the rounds that were begun last

        void LetIn(Attempt attempt, Dictionary<string, object> said, double now)
        {
            attempt.Seated = true;
            _seat.Knows(_aim.Device, _aim.Secret);
            _seat.Admitted(said, now);
            attempt.Carrier.Longest = Wire.Longest;
            bool known = _aim.Way == Way.Device && _keep.Macs.Any(each => each.Device == _aim.Device && Crypto.Same(each.Host, attempt.Reach.Shown));
            // from now on there is one way back, to this Mac alone
            _aim.Way = Way.Device;
            _aim.Pin = attempt.Reach.Shown;
            _aim.Device = _seat.Device;
            _aim.Secret = _seat.Secret;
            _aim.Proof = _going = null;
            _seatedAt = now;
            _trouble = null;
            _confirmed = false;
            Nearby?.Search(this, false);
            _seat.Note("link", null, "what", attempt.By == CarrierKind.Spare ? "spare" : "websocket", "code", attempt.By == CarrierKind.Spare ? _byWhy : null);
            if (known) Keeps();             // it may be somewhere else now, or have another name
        }

        /// <summary>A `bye` before anybody was let in.</summary>
        void TurnedAway(Attempt attempt, Dictionary<string, object> bye, double now)
        {
            string code = bye.Text("code") ?? "not_understood";
            Knock knock = attempt.Knock;
            Drops(attempt);
            if (_seat.Participant != null) { Over(code, bye); return; }
            switch (code)
            {
                case "wrong_version": case "wrong_catalog": case "lacks":
                    Stops(Trouble.Builds(code, Nearby.Plain(bye.Text("build")), _me.Build, bye.Text("update")));
                    return;
                case "wait": case "busy": case "not_pairing": case "occupied":
                    // the Mac never began the rounds, and nothing of the code was shown to it
                    bool holds = _going != null && !knock.Revealed;
                    if (holds) _used.Remove(_going);
                    if ((code == "wait" || code == "busy") && !_once)
                    {
                        double seconds = code == "busy" ? 1.0 : Math.Max(1.0, (bye.Number("wait_ms") ?? 1000.0) / 1000.0);
                        _once = _waits = true;
                        _nextAt = now + seconds;
                        _trouble = Trouble.Of(code);
                        if (holds && seconds <= WaitsWithCode) _typed = _going;
                        return;
                    }
                    break;
                case "wrong_code":
                    _trouble = Trouble.Of(code);            // and there is another one on its screen
                    _nextAt = now;
                    return;
                case "silent":
                    if (knock.Asked) break;
                    _nextAt = now;                          // it was the wearer who took their time
                    return;
                case "too_long": case "too_many": case "too_fast": case "out_of_order": case "not_understood":
                    if (_once || _aim.Way == Way.Code && knock.Asked) break;
                    _once = true;
                    _nextAt = now;
                    return;
            }
            if (code == "unknown_device" || code == "forgotten") Forgets();
            Stops(Trouble.Of(code, bye.Text("message")));
        }

        void Forgets()
        {
            byte[] host = _aim?.Pin;
            if (host != null) _later.Enqueue(() => _keep.Forget(host));
        }

        // ------------------------------------------------------------------ when it breaks

        CarrierKind _by;
        string _byWhy;          // why it is the spare
        bool _worked, _remembered;
        int _cuts;

        /// <summary>The reader has come to an end: something could not be read, or the line is gone.</summary>
        void Broke(Attempt attempt, Exception end)
        {
            double now = _clock();
            if (attempt.Seated) { Breaks(attempt, end is WireFault fault ? new Dictionary<string, object> { ["code"] = fault.Code } : null, now); return; }
            if (attempt.Knock != null && attempt.Knock.InRounds || end is NotThisMac)
            {
                // somebody may know a part of the code. The Mac is told, so that it shows another before the wearer looks
                bool rounds = _aim.Way == Way.Code;
                Drops(attempt);
                if (!rounds) { Stops(Trouble.Of("another_mac")); return; }
                SessionLog.Write("hosted", "what", "rounds_broken", "check", end is NotThisMac);
                _spends = true;
                _nextAt = now;
                return;
            }
            if (attempt.Knock != null && attempt.Knock.Greeted && !attempt.Knock.Asked)
            {
                Drops(attempt);
                _nextAt = now + Pauses[Math.Min(_tries++, Pauses.Length - 1)];          // it waited for the wearer, and was closed
                if (_tries > 5) Stops(Trouble.Of("cut_off"));
                return;
            }
            if (end is WireFault said) { Drops(attempt); Stops(Trouble.Of(said.Code)); return; }
            Failed(attempt, end == null ? new CarrierFailure("cut_off") : WebSocketCarrier.Why(attempt.Reach, end), end);
        }

        /// <summary>There was never a connection that anything could be said by.</summary>
        void Failed(Attempt attempt, CarrierFailure why, Exception end = null)
        {
            double now = _clock();
            string code = why.Code;
            Drops(attempt);
            _later.Enqueue(() => SessionLog.Write("hosted", "what", "no_connection", "by", attempt.By.ToString(), "at", attempt.Reach.Stage.ToString(), "code", code, "type", end != null ? Kinds(end) : null, "text", why.Platform && end != null ? Plainly(end) : null));
            bool unsure = code == "cut_off";
            if (attempt.By == CarrierKind.WebSocket)
            {
                if (why.Platform || unsure && !_worked && ++_cuts >= 2)
                {
                    _by = CarrierKind.Spare;
                    _byWhy = code;
                    _nextAt = now;
                    return;
                }
                if (unsure && !_worked) { _nextAt = now; return; }
            }
            else if (why.Platform || unsure || code == "no_spare")
            {
                string first = _byWhy;
                bool remembered = _remembered;
                _by = CarrierKind.WebSocket;
                _byWhy = null;
                _remembered = false;
                _cuts = 0;
                if (remembered) { _nextAt = now; return; }        // it was the way another time. Now the first one has its turn again
                if (first == "cut_off") code = first;
                else if (code != "no_spare") code = "spare_failed";
            }
            if (_seat.Participant != null && Returns(code, now)) return;
            if (_seat.Participant == null && code == "two_macs" && _doubts < Doubts)
            {
                _nextAt = now + Pauses[Math.Min(_doubts++, Pauses.Length - 1)];
                return;
            }
            if (_seat.Participant == null && _aim.Way == Way.Device && Elsewhere(now)) return;
            if (code == "unreachable" && _aim.Way == Way.Qr) code = "unreachable_qr";
            if (code == "another_mac" && _aim.Way == Way.Qr) code = "wrong_host";
            Stops(Trouble.Of(code));
        }

        /// <summary>A Mac that is known may have another address by now. It is looked for by its name for a while, and is believed when it shows its certificate.</summary>
        bool Elsewhere(double now)
        {
            if (Nearby == null) return false;
            if (_tries == 0) Nearby.Search(this, true);
            FoundMac there = Nearby.Macs.FirstOrDefault(each => each.Alias == _aim.Alias && (each.Address != _aim.Address || each.Port != _aim.Port));
            if (there != null && _tries < 100)
            {
                (_aim.Address, _aim.Port) = (there.Address, there.Port);
                _tries = 100;
                _nextAt = now;
                return true;
            }
            if (_tries >= 3) return false;
            _nextAt = now + Pauses[Math.Min(_tries++, Pauses.Length - 1)];
            return true;
        }

        /// <summary>A connection that had the seat is gone: with a `bye`, or by itself.</summary>
        void Breaks(Attempt attempt, Dictionary<string, object> bye, double now)
        {
            string code = bye.Text("code");
            Drops(attempt);
            _seat.Lost(code, now);
            if (_leavingSince != null) { Stops(null); return; }
            bool once = code == "silent" || code == "too_long" || code == "too_many" || code == "too_fast" || code == "out_of_order" || code == "not_understood";
            if (code != null && (!once || _once)) { Over(code, bye); return; }
            _once |= once;
            _nextAt = now + Pauses[0];
            _tries = 1;
        }

        /// <summary>The Mac has ended it.</summary>
        void Over(string code, Dictionary<string, object> bye)
        {
            if (_seat.LastEnd.HasValue) _lastEnd = _seat.LastEnd;
            if (code == "unknown_device" || code == "forgotten") Forgets();
            Stops(code == "left" ? null : Trouble.Of(code, bye.Text("message")));
        }

        /// <summary>For as long as the seat is kept it is tried again and again. At least once also when all that time went by in sleep.</summary>
        bool Returns(string code, double now)
        {
            if (code == "another_mac") return false;
            if (now - _seat.Until > Grace) return false;
            if (_tries >= 2) Nearby?.Search(this, true);
            FoundMac there = Nearby?.Macs.FirstOrDefault(each => each.Alias == _aim.Alias);
            if (there != null) (_aim.Address, _aim.Port) = (there.Address, there.Port);
            _nextAt = now + Pauses[Math.Min(_tries++, Pauses.Length - 1)];
            return true;
        }

        // ------------------------------------------------------------------ what is written down of a failure

        /// <summary>The kinds of an exception and of those inside it, and nothing that they say.</summary>
        static string Kinds(Exception e)
        {
            var kinds = new List<string>();
            for (; e != null && kinds.Count < 6; e = e.InnerException) kinds.Add(e.GetType().Name + (e is SocketException socket ? ":" + socket.SocketErrorCode : ""));
            return string.Join(">", kinds);
        }

        /// <summary>What the innermost says when it lies in this device: which method a build has left out stands only there. Without anybody's address.</summary>
        static string Plainly(Exception e)
        {
            while (e.InnerException != null) e = e.InnerException;
            if (e is SocketException || e is IOException) return null;
            string said = Regex.Replace(e.Message ?? "", @"[0-9]{1,3}(\.[0-9]{1,3}){3}(:[0-9]+)?", "an address");
            return said.Length <= 200 ? said : said.Substring(0, 200);
        }
    }
}
