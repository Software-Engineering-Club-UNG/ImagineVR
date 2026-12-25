using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The service that belongs to this app (docs/desktop-service.md): it starts it, says hello, watches it, starts it again when it falls over, and ends it.
    /// `Tick` goes on with that in each frame and never waits; what takes time is done on other threads and is heard of in a later Tick.
    /// It asks for nothing that costs anything, and what was asked for and not answered is not asked for again.
    /// </summary>
    public sealed partial class HostService : IReadiness
    {
        /// <summary>The version of docs/desktop-service.md that this app knows.</summary>
        public const int Contract = 2;

        /// <summary>For how many seconds: a first line is waited for, one that was told to go may take, one has to run before its falls are counted anew, and an answer is believed.</summary>
        public const double Patience = 60.0, Leaving = 10.0, Steady = 60.0, Fresh = 10.0;
        /// <summary>How long it is left alone after each fall. After the last of them it is for somebody to say.</summary>
        static readonly double[] Waits = { 1.0, 2.0, 4.0, 8.0 };

        /// <summary>Starts it, with this line on its input, or is null: there is no program, and `Without` says why.</summary>
        public Func<string, IServiceProcess> Start;
        public string Without;
        /// <summary>What tells this build of the app from every other: Home shows it, and a headset is told it.</summary>
        public static string Which => Application.isEditor ? "editor" : Application.buildGUID.Substring(0, 8);
        /// <summary>That and the version, in the few letters that the contract has for it.</summary>
        public static string Build => Lettered(Application.version + "-" + Which);

        public static string Lettered(string build)
        {
            string plain = Regex.Replace(build, "[^0-9A-Za-z.+_-]", "-");
            return plain.Length <= 64 ? plain : plain.Substring(plain.Length - 64);       // what tells two builds apart is at the end
        }

        /// <summary>The folder that is the service's to write in.</summary>
        public string Data;
        /// <summary>The way in, by its port and the secret that it was given.</summary>
        public Func<int, string, IServiceDoor> Door = (port, secret) => new ServiceDoor(port, secret);

        enum Phase { Unborn, Starting, Running, Between, Stopped, Ending }

        sealed class Left
        {
            public IServiceProcess Process;
            public double Since;
            public bool Killed;
        }

        Phase _phase;
        IServiceProcess _process;
        IServiceDoor _door;
        string _secret, _instance;
        double _now, _since, _again, _ask, _heard = double.NegativeInfinity;
        int _falls;
        bool _asking, _stale;
        string _code, _message;     // how the last one fell, until one runs
        bool _retry;
        Dictionary<string, object> _status;
        readonly List<Left> _left = new List<Left>();
        readonly ConcurrentQueue<Action> _done = new ConcurrentQueue<Action>();

        /// <summary>That of this Mac: the program that is packed or named, and the folder beside the app's own.</summary>
        public static HostService OfThisMac()
        {
            string program = ServiceProgram.Find(Environment.GetCommandLineArgs(), Application.platform == RuntimePlatform.OSXPlayer ? Application.dataPath : null, out string why);
            return new HostService
            {
                Start = program != null ? hello => new ServiceProcess(program, hello) : (Func<string, IServiceProcess>)null,
                Without = why,
                Data = Path.Combine(ImagineApp.Data, "service"),
                Keys = KeysOfThisMac()
            };
        }

        /// <summary>The user's own Keychain is for the app that they opened, and for no test, picture or editor.</summary>
        static IKeyStore KeysOfThisMac()
        {
#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
            if (!Profile.Disposable && !Application.isBatchMode) return new MacKeychain(Application.identifier);
#endif
            return new NoKeychain();
        }

        /// <summary>It has said that it listens, and hasn't ended since.</summary>
        public bool Runs => _phase == Phase.Running;
        /// <summary>The port of the app's own way in, or 0 as long as there is none.</summary>
        public int Port { get; private set; }
        /// <summary>The port for the app's world (docs/hosted-play.md).</summary>
        public int World { get; private set; }
        /// <summary>How many times it has been started. What it counts, it counts from the last.</summary>
        public int Starts { get; private set; }
        /// <summary>No process that this app started is there any more.</summary>
        public bool Gone => _process == null && _left.Count == 0;

        // ------------------------------------------------------------------ from its first line to its last

        /// <summary>Each frame, with the time in seconds.</summary>
        public void Tick(double now)
        {
            _now = now;
            if (_status != null && Known == null != _stale) { _stale = !_stale; News++; }
            for (int n = _done.Count; n > 0 && _done.TryDequeue(out Action each); n--) each();        // (what they ask for is for the next)
            SeeOut();
            switch (_phase)
            {
                case Phase.Unborn:
                    if (Start != null) Begin();
                    else Fell("no_program", Without, false);
                    break;
                case Phase.Starting:
                    if (_process.Said != null) Hear(_process.Said);
                    else if (_process.Ended != null) Fell("crashed", "The service ended as soon as it was started.", true);
                    else if (now - _since > Patience) Fell("too_slow", "The service didn't come up within a minute.", true);
                    break;
                case Phase.Running:
                    if (_process.Ended != null) { Fell("crashed", "The service stopped by itself.", true); break; }
                    if (now - _since > Steady) _falls = 0;
                    if (!_asking && now >= _ask) Look();
                    break;
                case Phase.Between:
                    if (now >= _again && _left.Count == 0) Begin();
                    break;
            }
        }

        static string Secret()
        {
            var random = new byte[32];
            using (RandomNumberGenerator source = RandomNumberGenerator.Create()) source.GetBytes(random);
            return Convert.ToBase64String(random).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        void Begin()
        {
            _phase = Phase.Starting;
            _since = _now;
            _secret = Secret();
            Starts++;
            TextAsset catalog = Resources.Load<TextAsset>("CatalogVersion");
            _process = Start(MiniJson.Serialize(new Dictionary<string, object>
            {
                ["contract"] = Contract, ["secret"] = _secret, ["data"] = Data, ["catalog"] = catalog != null ? catalog.text.Trim() : "", ["language"] = Statement.Language,
                ["build"] = Build
            }));
        }

        /// <summary>The one line that it says for itself.</summary>
        void Hear(string line)
        {
            Dictionary<string, object> said = MiniJson.ParseObject(line);
            string what = said.Text("event");
            if (what == "listening" && said.Number("contract") == Contract && said.Number("port") is double port && said.Number("world") is double world && said.Text("instance") is string instance)
            {
                _phase = Phase.Running;
                _since = _now;
                _instance = instance;
                Port = (int)port;
                World = (int)world;
                _door = Door(Port, _secret);
                _code = _message = null;
                _ask = _now;
                Up();
            }
            else if (what == "failed" && said.Text("code") is string code) Fell(code, said.Text("message") ?? "The service can't start.", said.Yes("retry"));
            else Fell("wrong_contract", "The app and its service are not of the same version. Install ImagineVR again.", false);
        }

        /// <summary>It is no more, or is told to go: what was known of it is forgotten, and it is started again if that may help and has not been tried too often.</summary>
        void Fell(string code, string message, bool retry)
        {
            LetGo();
            _code = code;
            _message = message;
            _retry = retry;
            if (retry && _falls < Waits.Length)
            {
                _phase = Phase.Between;
                _again = _now + Waits[_falls++];
            }
            else _phase = Phase.Stopped;
            if (code != "no_program") Debug.LogWarning("The service: " + code);
        }

        void LetGo()
        {
            _door?.Shut();
            _door = null;
            _secret = _instance = null;
            Port = World = 0;
            _status = null;
            _heard = double.NegativeInfinity;
            _asking = false;
            Down();
            if (_process == null) return;
            _process.LetGo();
            _left.Add(new Left { Process = _process, Since = _now });
            _process = null;
        }

        /// <summary>Those that were told to go: each has its time for it, and then it is ended.</summary>
        void SeeOut()
        {
            for (int i = _left.Count - 1; i >= 0; i--)
            {
                Left each = _left[i];
                if (each.Process.Ended != null) _left.RemoveAt(i);
                else if (!each.Killed && _now - each.Since > Leaving)
                {
                    each.Killed = true;
                    each.Process.Kill();
                }
            }
        }

        /// <summary>For somebody who has seen that it doesn't run, and says that it should be tried once more.</summary>
        public void TryAgain()
        {
            if (_phase != Phase.Stopped || !_retry) return;
            _falls = 0;
            _phase = Phase.Between;
            _again = _now;
        }

        /// <summary>The app is closing. It doesn't start again after this.</summary>
        public void End()
        {
            if (_phase == Phase.Ending) return;
            LetGo();
            _phase = Phase.Ending;
        }

        /// <summary>Waits until all of them are gone, for as long as that at most. Only for an app that has no more frames to show.</summary>
        public bool Wait(double seconds)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (; ; Thread.Sleep(5))
            {
                _left.RemoveAll(each => each.Process.Ended != null);
                if (Gone || watch.Elapsed.TotalSeconds >= seconds) return Gone;
            }
        }

        /// <summary>The app is gone without having waited: it does so now, and what is still there after that is ended.</summary>
        public void EndNow()
        {
            End();
            if (Wait(Leaving)) return;
            foreach (Left each in _left) each.Process.Kill();
            Wait(2.0);
        }

        // ------------------------------------------------------------------ asking it

        void Look()
        {
            _asking = true;
            IServiceDoor door = _door;
            Ask("/control/status", false, null, 5f, answer =>
            {
                if (door != _door) return;      // it was asked of one that has gone since, and the next has been asked itself
                _asking = false;
                bool news = answer.Good && answer.Said.Text("instance") == _instance;
                if (news)
                {
                    _status = answer.Said;
                    SeeRoom(_status.Under("room"));
                    _heard = _now;
                    News++;
                    Forgotten();
                }
                _ask = _now + (!news || Busy ? 1.0 : 3.0);
            });
        }

        /// <summary>Something is happening that somebody may be watching.</summary>
        bool Busy
        {
            get
            {
                string fetching = _status.Under("speech").Under("download").Text("state");
                return _status.Text("state") == "loading_speech" || fetching == "running" || fetching == "checking";
            }
        }

        /// <summary>
        /// Asks it once. `then` is called in a later Tick, with nothing if it doesn't run, or fell over meanwhile: then nobody knows what became of what
        /// was asked, and it is not asked again.
        /// </summary>
        void Ask(string path, bool post, Dictionary<string, object> said, float seconds, Action<ServiceAnswer> then)
        {
            IServiceDoor door = _door;
            if (door == null) { _done.Enqueue(() => then(ServiceAnswer.Lost)); return; }
            door.Ask(path, post, said != null ? MiniJson.Serialize(said) : null, seconds, answer => _done.Enqueue(() =>
            {
                if (door == _door) then(answer);
                else then(ServiceAnswer.Lost);
            }));
        }

        /// <summary>The way that a world of this app has to the service that runs now. It is not open yet.</summary>
        public HostedWorld Speaks(IAuthority world) =>
            new HostedWorld(Port, World, _secret, world, trace: new HeadsetTrace(Path.Combine(Data, "trace"), Build, () => HostedClock.Now, "host"));

        internal Dictionary<string, object> HostedRoom => Known.Under("room");
        internal bool HostingOpen { get; private set; }

        void SeeRoom(Dictionary<string, object> room)
        {
            if (room.Text("state") is string state) HostingOpen = state != "closed";
        }

        internal void Hosting(string route, bool post, Dictionary<string, object> body, Action<ServiceAnswer> then)
        {
            if (route == "room/open") HostingOpen = true;
            Ask("/control/" + route, post, body, 5f, answer =>
            {
                if (answer.Good && (route == "room" || route.StartsWith("room/", StringComparison.Ordinal)))
                    SeeRoom(answer.Said);
                then(answer);
            });
        }

        // ------------------------------------------------------------------ how everything is

        /// <summary>What it last said of itself, unless that is too long ago to go by.</summary>
        Dictionary<string, object> Known => _status != null && _now - _heard <= Fresh ? _status : null;

        public Standing Of(Part part)
        {
            switch (part)
            {
                case Part.Service: return Itself();
                case Part.Speech:
                    Dictionary<string, object> speech = Known.Under("speech");
                    string code = speech.Text("code");
                    Dictionary<string, object> coming = speech.Under("download");
                    if (speech.Text("state") == "missing" && coming.Text("state") == "running")
                        return new Standing { State = "fetching", Message = HostWords.Of(coming.Number("done") ?? 0.0, coming.Number("size") ?? 0.0) + " are here." };
                    return new Standing { State = speech.Text("state"), Code = code, Message = speech.Text("message"), Retry = code == "load_failed" || code == "not_heard" };
                case Part.Provider:
                    Dictionary<string, object> building = Known.Under("generation");
                    bool claude = building.Text("by") == "claude";
                    if (building != null && Key == KeyPlace.Reading && !claude) return new Standing { State = "unknown", Code = "reading" };
                    string why = claude && building.Text("state") == "not_ready" && ClaudeIs == "connected" ? "claude_connected" : building.Text("why");
                    return new Standing { State = building.Text("state"), Code = why, Message = building.Text("message") };
                default: return new Standing { State = HostedRoom.Text("state") };
            }
        }

        Standing Itself()
        {
            switch (_phase)
            {
                case Phase.Running: return new Standing { State = Known != null ? _status.Text("state") : _heard < 0.0 ? "starting" : null };
                case Phase.Stopped: return new Standing { State = "failed", Code = _code, Message = _message, Retry = _retry };
                case Phase.Ending: return new Standing { State = "stopping" };
                default: return _code == null ? new Standing { State = "starting" } : new Standing { State = "starting", Code = "again", Message = _message };
            }
        }

        /// <summary>Tries again what may go better if nothing is changed.</summary>
        public void Mend(Part part)
        {
            if (part == Part.Service) TryAgain();
            else if (part == Part.Speech) TrySpeech(null);
        }
    }
}
