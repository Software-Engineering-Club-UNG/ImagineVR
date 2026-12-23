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
        public bool IsAudio;
        public bool IsEvent;        // asked by the world (a story's `direct`), not said by the user
        public bool FromUser;       // said or typed by the user, and so addressed to someone
        public string Recipient;    // who it was said to, fixed when it was said: a character's id, or null for the builder
        public float StartedAt;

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

    /// <summary>Talks to the server: posts a request and feeds each line of the streamed reply into a Turn as it arrives.</summary>
    public sealed class TurnClient : MonoBehaviour
    {
        public ImagineSettings Settings;
        public World World;
        string _resettingSession;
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
        /// <summary>The id of the character the user is facing and close to, whom what they say is addressed to; null for the builder.</summary>
        public Func<string> TalkTo;

        /// <summary>
        /// What this headset plays: the third version of the language (play-v1) and, where the two
        /// picture shaders run, generated pictures (gen-v1). Voices need only play-v1.
        /// </summary>
        public static string Capabilities => Pictures.Supported ? "structures-v1,structures-v2,play-v1,gen-v1" : "structures-v1,structures-v2,play-v1";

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
            SessionId = Guid.NewGuid().ToString("N");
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

        public Turn SendText(string text)
        {
            var turn = new Turn { StartedAt = Time.time, FromUser = true, Recipient = TalkTo?.Invoke() };
            byte[] body = Encoding.UTF8.GetBytes(MiniJson.Serialize(new Dictionary<string, object> { ["text"] = text }));
            StartCoroutine(Run(turn, body, "application/json"));
            return turn;
        }

        public Turn SendAudio(byte[] wav)
        {
            var turn = new Turn { StartedAt = Time.time, IsAudio = true, FromUser = true, Recipient = TalkTo?.Invoke() };
            StartCoroutine(Run(turn, wav, "audio/wav"));
            return turn;
        }

        /// <summary>A story's turning point: the world asks the director what happens next (the `direct` action).</summary>
        public Turn SendEvent(string note)
        {
            var turn = new Turn { StartedAt = Time.time, IsEvent = true };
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

        sealed class LineHandler : DownloadHandlerScript
        {
            readonly Turn _turn;
            readonly List<byte> _pending = new List<byte>(512);
            public float LastData;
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
                Lines++;
                bool ok = Statement.TryParse(line, out Statement s);
                SessionLog.Write("recv", "turn", Number, "line", line, "understood", ok);
                if (ok) _turn.Push(s);
            }
        }

        IEnumerator Run(Turn turn, byte[] body, string contentType)
        {
            _open.Add(turn); // include turns waiting for playback or snapshot upload in cancellation
            try { yield return RunCurrent(turn, body, contentType, SessionId); }
            finally { _open.Remove(turn); }
        }

        IEnumerator RunCurrent(Turn turn, byte[] body, string contentType, string session)
        {
            Conductor conductor = GetComponent<Conductor>();
            while (_resettingSession == session || conductor != null && !conductor.IsCurrent(turn)) { if (turn.Closed) yield break; yield return null; }
            if (turn.Closed) yield break;
            // they were speaking to someone who has gone since: it is not quietly told to anyone else
            if (!string.IsNullOrEmpty(turn.Recipient) && !StillThere(turn.Recipient))
            {
                SessionLog.Write("send", "result", "recipient gone", "to", turn.Recipient);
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
                SessionLog.Write("send", "turn", handler.Number, "type", contentType, "bytes", body.Length, "pose", pose,
                    "text", contentType == "application/json" ? Encoding.UTF8.GetString(body) : null, "session", SessionId);
                float started = Time.realtimeSinceStartup;
                UnityWebRequestAsyncOperation op = request.SendWebRequest();
                while (!op.isDone)
                {
                    float now = Time.realtimeSinceStartup;
                    if (turn.Closed) break;
                    if (now - handler.LastData > Settings.LineTimeout || now - started > Settings.TotalTimeout)
                    {
                        request.Abort();
                        _open.Remove(turn);
                        SessionLog.Write("reply", "turn", handler.Number, "result", "timed out", "seconds", now - started, "lines", handler.Lines);
                        Doubt = true;
                        turn.Fail("The server stopped answering. What's built so far stays; try again.");
                        yield break;
                    }
                    yield return null;
                }
                _open.Remove(turn);
                SessionLog.Write("reply", "turn", handler.Number, "result", request.result.ToString(), "status", (int)request.responseCode,
                    "error", request.error, "seconds", Time.realtimeSinceStartup - started, "lines", handler.Lines, "finished", turn.SawDone);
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

        /// <summary>
        /// A saved place was loaded: the server is given the statements that build it, so that what is
        /// asked next is about this place. Turns wait for it, as they do for a reset.
        /// </summary>
        public IEnumerator RestoreSession(string statements)
        {
            string target = SessionId;
            _resettingSession = target;
            using (var request = new UnityWebRequest(Url("/v1/session/restore"), UnityWebRequest.kHttpVerbPOST))
            {
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(statements)) { contentType = "application/x-ndjson" };
                request.downloadHandler = new DownloadHandlerBuffer();
                Headers(request, target);
                request.timeout = 40;   // the turn that asked for the load may still be finishing
                yield return request.SendWebRequest();
                SessionLog.Write("saves", "what", "server restore", "result", request.result.ToString(), "status", (int)request.responseCode);
            }
            if (_resettingSession == target) _resettingSession = null;
        }

        /// <summary>Tells the server to forget a conversation: this one, or an old one that was replaced.</summary>
        public IEnumerator ResetSession(string session = null)
        {
            string target = session ?? SessionId;
            if (target == SessionId) _resettingSession = target;
            using (var request = new UnityWebRequest(Url("/v1/session/reset"), UnityWebRequest.kHttpVerbPOST))
            {
                request.downloadHandler = new DownloadHandlerBuffer();
                Headers(request, target);
                request.timeout = 5;
                yield return request.SendWebRequest();
            }
            if (_resettingSession == target) _resettingSession = null;
        }
    }
}
