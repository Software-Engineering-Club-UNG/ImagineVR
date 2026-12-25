using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace ImagineVR
{
    /// <summary>One request and the statements that came back for it.</summary>
    public sealed class Turn
    {
        public readonly Queue<Statement> Incoming = new Queue<Statement>();
        public bool Closed;             // nothing more will arrive
        public bool SawDone;
        public object PromptHandle;     // terminal line to fill in when the transcript arrives
        public object NoteHandle;       // terminal line that says it waits
        public int Number;              // what the user knows it by if it had to wait: 1 to 9, or 0
        public bool IsAudio;
        public bool IsEvent;        // asked by the world (a story's `direct`), not said by the user
        public bool FromUser;       // said or typed by the user, and so addressed to someone
        public string Recipient;    // who it was said to, fixed when it was said: a character's id, or null for the builder
        public float StartedAt;
        public string Said;         // the words, once they are known; null for a story's
        public bool Sent;           // the server has it, and remembers what it answers whether or not that is played
        public bool Private;        // they may be saying what they prefer of everything: the log has none of it (see Preferences)
        public bool Preferred;      // what they prefer went with it, and the answer may speak of that
        public bool Forgotten;      // the server did not know the place it is about: it was told, and asked once more
        /// <summary>What the server's log and the headset's both call this request: chance and nothing else. A turn that was never asked of a server has none.</summary>
        public string Request;
        public int Attempts;        // how many times it has been sent
        public float FirstLine = -1f;       // seconds from the asking to the first of the reply, of the last attempt; -1: none came

        public void Push(Statement s)
        {
            if (Closed) return;
            Incoming.Enqueue(s);
            if (s.Op == "done") { SawDone = true; Closed = true; }
        }

        /// <summary>Ends the turn locally with a problem the user can read.</summary>
        public void Fail(string message)
        {
            if (Closed) return;
            Incoming.Enqueue(Statement.Make("error", "message", message, "retryable", true));
            Incoming.Enqueue(Statement.Make("done", "outcome", "failed"));
            SawDone = true;
            Closed = true;
        }
    }

    /// <summary>Whether something asked now would be built: answering is not the same as able to.</summary>
    public enum ServerState { Unchecked, Unreachable, TokenRejected, NoModel, Ready }

    /// <summary>
    /// Does the server remember the place the user is in? `Telling` while it is being told of it, `Behind`
    /// when it would not or could not be told: the place is as good as ever, but nothing can be asked about it.
    /// </summary>
    public enum RestoreState { InStep, Telling, Behind }

    /// <summary>Talks to the server: posts a request and feeds each line of the streamed reply into a Turn as it arrives.</summary>
    public sealed partial class TurnClient : MonoBehaviour
    {
        public ImagineSettings Settings;
        public World World;
        public string SessionId { get; private set; }
        public string CatalogVersion = "";
        /// <summary>
        /// Says where the user is standing and facing, as "x,z,yaw", or "home" in the dark room.
        /// Sent with each turn so the server can have things built around the user.
        /// </summary>
        public Func<string> Pose;
        /// <summary>What the user holds and rides, as a short sentence for the model. Sent with every turn.</summary>
        public Func<string> UserState;
        /// <summary>The game as the headset keeps it ("score 3; stage wave_2; health 80"), for the model. Sent with every turn.</summary>
        public Func<string> PlayState;
        /// <summary>What became here of what the server sent before the request of this number, in this session, in so many letters (see Outcomes). Sent with every turn; none waits for it.</summary>
        public Func<int, string, int, string> Outcomes;
        /// <summary>What the user prefers in every place, as far as they have it switched on, or null (see Preferences). Sent with every turn, and kept by no one but this headset.</summary>
        public Func<string> Preferences;
        /// <summary>How many changes can be undone and how many redone here, as "3,1" (see Saves.Undo.cs). Sent with every turn; it also says that a `history` statement means something here.</summary>
        public Func<string> History;
        /// <summary>For what the headset says of itself in one request: some proxies take no more than 8 KB of headers.</summary>
        const int MostSaid = 6500;
        /// <summary>The id of the character the user is facing and close to, whom what they say is addressed to; null for the builder.</summary>
        public Func<string> TalkTo;

        /// <summary>
        /// What this headset plays: the third version of the language (play-v1) and, where the two
        /// picture shaders run, generated pictures (gen-v1). Voices need only play-v1. Its saves can be renamed, and
        /// deleted ones fetched back (saves-v2); what stands can be changed by exact amounts (edits-v1).
        /// It keeps with a place the colours and finishes it is built in (style-v1): that is for the server's writers, and changes nothing here.
        /// And it keeps what the user prefers in every place (prefs-v1), and says when what they want to do can be done, as soon as all it
        /// takes stands (ready-v1). It shows where the thing is that an objective is about (goal-v1).
        /// </summary>
        public static string Capabilities => Pictures.Supported ? "structures-v1,structures-v2,play-v1,saves-v2,edits-v1,style-v1,prefs-v1,ready-v1,locks-v1,gen-v1,goal-v1" : "structures-v1,structures-v2,play-v1,saves-v2,edits-v1,style-v1,prefs-v1,ready-v1,locks-v1,goal-v1";

        /// <summary>A turn failed in a way the last check may not know of: the server is worth asking about again.</summary>
        public bool Doubt;

        readonly List<Turn> _open = new List<Turn>();
        int _count;

        void Awake()
        {
            NewSession();
        }

        /// <summary>Starts a conversation the server has never seen, and drops whatever was still on its way.</summary>
        public string NewSession()
        {
            string old = SessionId;
            foreach (Turn turn in _open) turn.Closed = true;   // their requests stop on the next frame
            _open.Clear();
            _telling++;         // a place that was still to be told is left too
            _lostTalk = false;
            _retryAt = Never;
            SessionId = Guid.NewGuid().ToString("N");
            Became(RestoreState.InStep);
            return old;
        }

        string Url(string path) => Settings.ServerUrl.TrimEnd('/') + path;

        void Headers(UnityWebRequest request, string session = null)
        {
            request.SetRequestHeader("X-Client-Capabilities", Capabilities);
            request.SetRequestHeader("X-App-Token", Settings.AppToken);
            request.SetRequestHeader("X-Session-Id", session ?? SessionId);
            if (!string.IsNullOrEmpty(CatalogVersion)) request.SetRequestHeader("X-Catalog-Version", CatalogVersion);
        }

        static string NewRequest() => Guid.NewGuid().ToString("N").Substring(0, 16);

        public Turn SendText(string text)
        {
            var turn = new Turn { Request = NewRequest(), StartedAt = Time.time, Said = text, FromUser = true, Recipient = TalkTo?.Invoke(), Private = ImagineVR.Preferences.Spoken(text) };
            byte[] body = Encoding.UTF8.GetBytes(MiniJson.Serialize(new Dictionary<string, object> { ["text"] = text }));
            StartCoroutine(Run(turn, body, "application/json"));
            return turn;
        }

        public Turn SendAudio(byte[] wav)
        {
            var turn = new Turn { Request = NewRequest(), StartedAt = Time.time, IsAudio = true, FromUser = true, Recipient = TalkTo?.Invoke() };
            StartCoroutine(Run(turn, wav, "audio/wav"));
            return turn;
        }

        /// <summary>A story's turning point: the world asks the director what happens next (the `direct` action).</summary>
        public Turn SendEvent(string note)
        {
            var turn = new Turn { Request = NewRequest(), StartedAt = Time.time, IsEvent = true };
            byte[] body = Encoding.UTF8.GetBytes(MiniJson.Serialize(new Dictionary<string, object> { ["event"] = note }));
            StartCoroutine(Run(turn, body, "application/json"));
            return turn;
        }

        /// <summary>
        /// A line a rule speaks, long after the turn that wrote it: asks the server for its voice.
        /// The callback gets the address of the clip, or null when nothing on the server can speak.
        /// </summary>
        public IEnumerator Voice(string text, string voice, Action<string> callback)
        {
            using (var request = new UnityWebRequest(Url("/v1/speak"), UnityWebRequest.kHttpVerbPOST))
            {
                var body = new Dictionary<string, object> { ["text"] = text };
                if (!string.IsNullOrEmpty(voice)) body["voice"] = voice;
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(MiniJson.Serialize(body))) { contentType = "application/json" };
                request.downloadHandler = new DownloadHandlerBuffer();
                Headers(request);
                request.SetRequestHeader("Content-Type", "application/json");
                request.timeout = 10;
                yield return request.SendWebRequest();
                string url = null;
                if (request.result == UnityWebRequest.Result.Success)
                {
                    Dictionary<string, object> reply = MiniJson.ParseObject(request.downloadHandler.text);
                    if (reply != null && reply.TryGetValue("audio", out object a)) url = a as string;
                }
                callback(url);
            }
        }

        /// <summary>No builder is waited for longer than that, whatever it says.</summary>
        const float LongestTurn = 3600f;

        sealed class LineHandler : DownloadHandlerScript
        {
            readonly Turn _turn;
            readonly List<byte> _pending = new List<byte>(512);
            public float LastData;
            /// <summary>How long whoever builds may take for all of it, in seconds: Claude thinks first, and says so with each `status` (#325). 0: nothing was said of it.</summary>
            public float AtMost;
            public int Number, Lines;

            public LineHandler(Turn turn) : base(new byte[4096])
            {
                _turn = turn;
                LastData = Time.realtimeSinceStartup;
            }

            protected override bool ReceiveData(byte[] data, int length)
            {
                LastData = Time.realtimeSinceStartup;
                for (int i = 0; i < length; i++)
                {
                    byte b = data[i];
                    if (b == (byte)'\n') Flush();
                    else _pending.Add(b);
                }
                return true;
            }

            protected override void CompleteContent() { Flush(); }

            void Flush()
            {
                if (_pending.Count == 0) return;
                string line = Encoding.UTF8.GetString(_pending.ToArray());
                _pending.Clear();
                if (line.Trim().Length == 0) return;   // the server's keep-alive
                if (Lines == 0) _turn.FirstLine = Time.time - _turn.StartedAt;
                Lines++;
                bool ok = Statement.TryParse(line, out Statement s);
                if (ok && (s.Op == "transcript" && ImagineVR.Preferences.Spoken(s.Str("text")) || s.Op == "prefs" && s.Str("act") != "applied")) _turn.Private = true;
                SessionLog.Write("recv", "turn", Number, "line", ok ? ImagineVR.Preferences.ForLog(_turn, s, line) : _turn.Private ? null : line, "understood", ok);
                if (!ok) return;
                if (s.Op == "status" && s.Num("at_most") > 0f) AtMost = Mathf.Min(s.Num("at_most"), LongestTurn);
                s.Turn = Number;
                s.Line = Lines;
                _turn.Push(s);
            }
        }

        IEnumerator Run(Turn turn, byte[] body, string contentType)
        {
            _open.Add(turn); // include turns waiting for playback or snapshot upload in cancellation
            try
            {
                yield return RunCurrent(turn, body, contentType);
                if (turn.Forgotten) yield return Again(turn, body, contentType);
            }
            finally { _open.Remove(turn); }
        }

        IEnumerator RunCurrent(Turn turn, byte[] body, string contentType)
        {
            Conductor conductor = GetComponent<Conductor>();
            while (conductor != null && !conductor.IsCurrent(turn)) { if (turn.Closed) yield break; yield return null; }
            // what the server remembers is another place: it is told of this one first, or the turn is given back
            if (!turn.Closed) RetryRestore();
            while (Restored == RestoreState.Telling) { if (turn.Closed) yield break; yield return null; }
            if (turn.Closed) yield break;
            if (Restored == RestoreState.Behind)
            {
                SessionLog.Write("send", "result", "server behind", "request", turn.Request);
                turn.Fail("The server could not be given this place, so that was not sent. Nothing here is lost: say it again to try once more.");
                yield break;
            }
            string session = SessionId;     // now, and not when it was said: a place may have been loaded since
            SayWhatIsLost(turn);
            // they were speaking to someone who has gone since: it is not quietly told to anyone else
            if (!string.IsNullOrEmpty(turn.Recipient) && !StillThere(turn.Recipient))
            {
                SessionLog.Write("send", "result", "recipient gone", "to", turn.Recipient, "request", turn.Request);
                turn.Fail(NameOf(turn.Recipient) + " is no longer here, so that was not sent to anyone. Say it again.");
                yield break;
            }
            using (var request = new UnityWebRequest(Url("/v1/turn"), UnityWebRequest.kHttpVerbPOST))
            {
                var handler = new LineHandler(turn) { Number = ++_count };
                string pose = Pose != null ? Pose() : null;
                request.uploadHandler = new UploadHandlerRaw(body) { contentType = contentType };
                request.downloadHandler = handler;
                Headers(request, session);
                request.SetRequestHeader("Content-Type", contentType);
                request.SetRequestHeader("Accept", "application/x-ndjson");
                if (!string.IsNullOrEmpty(pose)) request.SetRequestHeader("X-User-Pose", pose);
                // what is in their hands and what they are riding, in a sentence: the headset's own account, for the model
                string state = UserState != null ? UserState() : null;
                if (!string.IsNullOrEmpty(state)) request.SetRequestHeader("X-User-State", state);
                string play = PlayState != null ? PlayState() : null;
                if (!string.IsNullOrEmpty(play)) request.SetRequestHeader("X-Play-State", Ascii(play));
                if (!string.IsNullOrEmpty(turn.Recipient)) request.SetRequestHeader("X-Talk-To", turn.Recipient);
                if (History != null) request.SetRequestHeader("X-History", History());
                string preferences = Preferences?.Invoke();
                if (!string.IsNullOrEmpty(preferences)) request.SetRequestHeader("X-Preferences", preferences);
                turn.Preferred = !string.IsNullOrEmpty(preferences);
                string outcomes = Outcomes?.Invoke(handler.Number, session, MostSaid - (state ?? "").Length - Mathf.Min((play ?? "").Length, 900) - (preferences ?? "").Length);
                if (!string.IsNullOrEmpty(outcomes)) request.SetRequestHeader("X-Outcomes", outcomes);
                if (Built != null && Built()) request.SetRequestHeader("X-Session-Expected", "yes");
                turn.Attempts++;
                turn.FirstLine = -1f;
                if (!string.IsNullOrEmpty(turn.Request))        // an older server reads past both
                {
                    request.SetRequestHeader("X-Request-Id", turn.Request);
                    request.SetRequestHeader("X-Request-Attempt", turn.Attempts.ToString());
                }
                SessionLog.Write("send", "turn", handler.Number, "type", contentType, "bytes", body.Length, "pose", pose,
                    "text", contentType == "application/json" && !turn.Private ? Encoding.UTF8.GetString(body) : null, "session", session,
                    "request", turn.Request, "attempt", turn.Attempts, "waited", Time.time - turn.StartedAt);
                float started = Time.realtimeSinceStartup;
                turn.Sent = true;
                UnityWebRequestAsyncOperation op = request.SendWebRequest();
                while (!op.isDone)
                {
                    float now = Time.realtimeSinceStartup;
                    if (turn.Closed) break;
                    if (now - handler.LastData > Settings.LineTimeout || now - started > (handler.AtMost > 0f ? handler.AtMost + Settings.AfterItsTime : Settings.TotalTimeout))
                    {
                        request.Abort();
                        _open.Remove(turn);
                        SessionLog.Write("reply", "turn", handler.Number, "result", "timed out", "seconds", now - started, "lines", handler.Lines,
                            "request", turn.Request, "attempt", turn.Attempts, "first", turn.FirstLine);
                        Doubt = true;
                        turn.Fail("The server stopped answering. What's built so far stays; try again.");
                        yield break;
                    }
                    yield return null;
                }
                _open.Remove(turn);
                SessionLog.Write("reply", "turn", handler.Number, "result", request.result.ToString(), "status", (int)request.responseCode,
                    "error", request.error, "seconds", Time.realtimeSinceStartup - started, "lines", handler.Lines, "finished", turn.SawDone,
                    "request", turn.Request, "attempt", turn.Attempts, "first", turn.FirstLine);
                if (turn.Closed) yield break;

                if (request.result == UnityWebRequest.Result.ConnectionError)
                {
                    Doubt = true;
                    turn.Fail("I can't reach the server. Check the connection and try again.");
                }
                else if (request.responseCode == 401)
                {
                    Doubt = true;
                    turn.Fail("The server rejected this app's token.");
                }
                else if (request.responseCode == 409)
                {
                    Unknown(turn);
                }
                else if (request.responseCode == 429)
                {
                    turn.Fail("Too many requests at once. Give it a moment.");
                }
                else if (request.responseCode >= 400)
                {
                    turn.Fail("The server couldn't handle that (" + request.responseCode + "). Try again.");
                }
                else if (!turn.SawDone)
                {
                    turn.Fail("The reply was cut off. What's built so far stays; try again.");
                }
            }
        }

        /// <summary>A character's id as something to call them by.</summary>
        public static string NameOf(string id) => id.Replace('_', ' ');

        /// <summary>Is there still someone by this id to speak to: one knocked over who will get up again counts.</summary>
        static bool StillThere(string id)
        {
            foreach (Creature c in Creature.All) if (c != null && c.GroupId == id && c.Talks && !c.Finished) return true;
            return false;
        }

        /// <summary>HTTP headers carry plain ASCII: anything else in a counter's text is left out rather than refused.</summary>
        static string Ascii(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char c in text) if (c >= 32 && c < 127) sb.Append(c);
            return sb.Length > 900 ? sb.ToString(0, 900) : sb.ToString();
        }

        /// <summary>Asks the server whether it is up. The callback gets null when it is not.</summary>
        public IEnumerator Health(Action<Dictionary<string, object>> callback)
        {
            using (UnityWebRequest request = UnityWebRequest.Get(Url("/v1/health")))
            {
                request.timeout = 5;
                yield return request.SendWebRequest();
                Dictionary<string, object> result = null;
                if (request.result == UnityWebRequest.Result.Success) result = MiniJson.ParseObject(request.downloadHandler.text);
                callback(result);
            }
        }

        /// <summary>
        /// Can something be built: is the server there, does it take this app's token, and has it a model?
        /// Nothing it remembers is touched. The second argument is what it said of its health, or null.
        /// </summary>
        public IEnumerator Check(Action<ServerState, Dictionary<string, object>> callback)
        {
            Dictionary<string, object> health = null;
            yield return Health(h => health = h);
            if (health == null) { callback(ServerState.Unreachable, null); yield break; }
            // health is open to anyone. An empty line to speak is turned away on the token first and on
            // the line after, so it tries the token and costs, says and forgets nothing.
            using (var request = new UnityWebRequest(Url("/v1/speak"), UnityWebRequest.kHttpVerbPOST))
            {
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes("{}")) { contentType = "application/json" };
                request.downloadHandler = new DownloadHandlerBuffer();
                Headers(request);
                request.timeout = 5;
                yield return request.SendWebRequest();
                bool offline = health.TryGetValue("model", out object model) && model as string == "offline";
                if (request.result == UnityWebRequest.Result.ConnectionError) callback(ServerState.Unreachable, null);
                else if (request.responseCode == 401) callback(ServerState.TokenRejected, health);
                else callback(offline ? ServerState.NoModel : ServerState.Ready, health);
            }
        }

        // ------------------------------------------------------------------ the place the server remembers
        //
        // The server knows a place by the statements it has sent. When the headset puts up a place of its own
        // accord it tells the server what builds it, and until the server says it has that, what it remembers
        // is somewhere else and nothing is asked of it. Each attempt is a conversation of its own, taken up
        // only when it is answered: whatever happens to an earlier attempt, late or half done, happens in a
        // conversation nobody is in, and the turn that asked for the place can finish in the old one.

        const float Never = float.PositiveInfinity;

        /// <summary>The statements that build the place as it stands, one a line. Asked for at every attempt.</summary>
        public Func<string> Place;
        public RestoreState Restored { get; private set; }
        /// <summary>`Restored` is something else now. In the main thread.</summary>
        public event Action<RestoreState> RestoredChanged;
        /// <summary>Seconds an attempt may take; and from a failed one to the next, at first and at most.</summary>
        public int RestoreTimeout = 20;
        public float RetryFirst = 3f, RetryMost = 30f;

        int _telling;           // the attempt that counts: an answer to any before it is out of date
        float _retryAt = Never, _retryWait;
        bool _goesOn;

        /// <summary>
        /// The user is in a place the server did not build: it is told, and told again until it has it.
        /// `goesOn`: it is the place they were in, of which the server remembers more than there is (a turn was
        /// stopped), so what was said in it still holds.
        /// </summary>
        public void Restore(bool goesOn = false)
        {
            // (not when it is still to be told of a load: the conversation there is, is about the place before that)
            _goesOn = goesOn && (_goesOn || Restored == RestoreState.InStep);
            _retryWait = RetryFirst;
            Tell();
        }

        /// <summary>Tells the server at once, if it is behind and not being told already. True when that was begun.</summary>
        public bool RetryRestore()
        {
            if (Restored != RestoreState.Behind) return false;
            Tell();
            return true;
        }

        void Update() { if (Time.realtimeSinceStartup >= _retryAt) Tell(); }

        void Became(RestoreState state)
        {
            if (state == Restored) return;
            Restored = state;
            RestoredChanged?.Invoke(state);
        }

        void Tell()
        {
            _retryAt = Never;
            Became(RestoreState.Telling);
            StartCoroutine(Tell(++_telling, Place != null ? Place() : ""));
        }

        IEnumerator Tell(int attempt, string statements)
        {
            string session = Guid.NewGuid().ToString("N");
            using (var request = new UnityWebRequest(Url("/v1/session/restore"), UnityWebRequest.kHttpVerbPOST))
            {
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(statements)) { contentType = "application/x-ndjson" };
                request.downloadHandler = new DownloadHandlerBuffer();
                Headers(request, session);
                string forRequest = _restoringFor;
                if (!string.IsNullOrEmpty(forRequest)) request.SetRequestHeader("X-Request-Id", forRequest);
                if (_goesOn)
                {
                    request.SetRequestHeader("X-Continues-Session", SessionId);
                    // how far into the turn it had got: what is not among the statements and is further on than that never came, and the rest has gone again
                    string outcomes = Outcomes?.Invoke(_count + 1, SessionId, MostSaid);
                    if (!string.IsNullOrEmpty(outcomes)) request.SetRequestHeader("X-Outcomes", outcomes);
                }
                request.timeout = RestoreTimeout;
                UnityWebRequestAsyncOperation op = request.SendWebRequest();
                while (!op.isDone && attempt == _telling) yield return null;
                if (attempt != _telling) { request.Abort(); yield break; }     // another place since, or none
                long status = request.responseCode;
                SessionLog.Write("saves", "what", "server restore", "result", request.result.ToString(), "status", (int)status, "session", session, "request", forRequest);
                if (request.result == UnityWebRequest.Result.Success)
                {
                    string old = SessionId;
                    SessionId = session;
                    StartCoroutine(ResetSession(old));
                    _restoringFor = null;
                    Became(RestoreState.InStep);
                    yield break;
                }
                if (request.result == UnityWebRequest.Result.ConnectionError || status == 401) Doubt = true;
                // what it will not take now it will not take in a moment either: that waits to be asked for (RetryRestore)
                bool refused = status >= 400 && status < 500 && status != 408 && status != 429;
                if (!refused) _retryAt = Time.realtimeSinceStartup + _retryWait;
                _retryWait = Mathf.Min(_retryWait * 2f, RetryMost);
                Became(RestoreState.Behind);
            }
        }

        /// <summary>Tells the server to forget a conversation that was replaced. Never the one there is: something may have been said in it.</summary>
        public IEnumerator ResetSession(string old)
        {
            using (var request = new UnityWebRequest(Url("/v1/session/reset"), UnityWebRequest.kHttpVerbPOST))
            {
                request.downloadHandler = new DownloadHandlerBuffer();
                Headers(request, old);
                request.timeout = 5;
                yield return request.SendWebRequest();
            }
        }
    }
}
