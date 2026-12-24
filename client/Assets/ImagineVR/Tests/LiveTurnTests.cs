using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// A conversation between the ordinary app and the real server, on this machine and with a scripted model (#268):
    /// a place is built; something is taken up, the user walks on, and says the next thing out loud; the server forgets
    /// the place, is told of it again, and the change after that lands on the right thing.
    /// The first disagreement is named with the stage it happened in.
    /// </summary>
    public sealed class LiveTurnTests : InApp
    {
        LiveServer _live;
        string _folder, _failed;
        int _turnsOver;

        [SetUp]
        public void StartServer()
        {
            _failed = null;
            _turnsOver = 0;
            _folder = Path.Combine(Path.GetTempPath(), "imaginevr-live-" + Guid.NewGuid().ToString("N"));
            _live = new LiveServer(_folder);
        }

        [TearDown]
        public void StopServer()
        {
            _live.Dispose();
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        static Dictionary<string, object> Reply(string when, float delay, params string[] lines) =>
            new Dictionary<string, object> { ["when"] = when, ["delay"] = delay, ["lines"] = new List<object>(lines) };

        static Dictionary<string, object> Script(float firstDelay = 0f, string lastTarget = "crate") => new Dictionary<string, object>
        {
            ["heard"] = "put a barrel in front of me",
            ["director"] = new List<object>
            {
                Reply("build me a yard", firstDelay,
                    "{\"op\":\"spawn\",\"id\":\"tower\",\"asset\":\"lighthouse\",\"at\":[-12,0,25]}",
                    "{\"op\":\"spawn\",\"id\":\"crate\",\"asset\":\"crate\",\"at\":[4,0,7]}",
                    "{\"op\":\"give\",\"id\":\"scope\",\"asset\":\"scanner\"}",
                    "{\"op\":\"say\",\"text\":\"a yard with a lighthouse\"}"),
                Reply("put a barrel in front of me", 0f, "{\"op\":\"spawn\",\"id\":\"barrel\",\"asset\":\"barrel\",\"at\":[0,0,5]}"),
                Reply("make the crate bigger", 0f, "{\"op\":\"modify\",\"id\":\"" + lastTarget + "\",\"scale\":2}"),
            },
        };

        bool Expect(bool met, string stage, string what)
        {
            if (!met && _failed == null) _failed = stage + ": " + what;
            return met;
        }

        IEnumerator Await(Func<bool> met, string stage, string what, float seconds)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (!met())
            {
                if (Time.realtimeSinceStartup > end) { Expect(false, stage, what + " within " + seconds + " s"); yield break; }
                yield return null;
            }
        }

        IEnumerator Turned(Action say, string stage, float seconds)
        {
            int before = _turnsOver;
            say();
            yield return Await(() => _turnsOver > before, stage, "no reply", seconds);
            if (_failed != null) yield break;
            yield return Frames(30);       // what arrives settles where it goes
            Expect(_app.Terminal.State != TerminalState.Problem, stage, "the terminal reports a problem: " + Printed());
        }

        Vector3 Where(string id) => _app.World.Objects.Get(id).Items[0].Position;

        float Size(string id) => _app.World.Objects.Get(id).Items[0].Scale.x;

        bool Stands(string id) => _app.World.Objects.Get(id) != null && _app.World.Objects.Get(id).Items.Count > 0;

        static int Count(string log, string pattern) => Regex.Matches(log, pattern).Count;

        /// <summary>A quarter of a second of quiet, as a microphone gives it.</summary>
        static byte[] Recording()
        {
            const int rate = 16000, bytes = rate / 4 * 2;
            var wav = new MemoryStream();
            var w = new BinaryWriter(wav);
            w.Write("RIFF".ToCharArray()); w.Write(36 + bytes); w.Write("WAVEfmt ".ToCharArray());
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data".ToCharArray()); w.Write(bytes); w.Write(new byte[bytes]);
            return wav.ToArray();
        }

        IEnumerator Converse(float patience = 30f)
        {
            _live.Start();
            yield return Await(() => _live.Up, "server start", "it did not start serving", 300f);     // the first time, packages are fetched
            if (_failed != null) yield break;
            _app.Client.Settings.ServerUrl = _live.Url;
            _app.Client.Settings.AppToken = LiveServer.Token;
            _app.Conductor.TurnEnded += _ => _turnsOver++;
            var state = ServerState.Unchecked;       // as the app asks when it starts, which it does not in a test
            yield return _app.Client.Check((found, _) => state = found);
            if (!Expect(state == ServerState.Ready, "server start", "the app finds it " + state)) yield break;

            const string First = "first build";
            yield return Turned(() => _app.Conductor.SubmitText("build me a yard"), First, patience);
            if (_failed != null) yield break;
            Expect(Stands("tower") && Stands("crate"), First, "the lighthouse and the crate do not both stand here");
            Prop scope = null;
            foreach (Prop p in _app.World.Props.All) if (p != null && p.GroupId == "scope") scope = p;
            Expect(scope != null, First, "nothing was given");
            if (_failed != null) yield break;

            const string Second = "interaction and pose";
            _app.Rig.RightGrabber.enabled = false;      // or it lets go at once, as no grip is squeezed
            typeof(Grabber).GetMethod("Grab", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_app.Rig.RightGrabber, new object[] { scope, "test" });
            _app.Rig.transform.SetPositionAndRotation(new Vector3(20f, _app.Rig.transform.position.y, -30f), Quaternion.Euler(0f, 90f, 0f));
            yield return Frames(3);
            Vector3 head = _app.Rig.Head.position, look = _app.Rig.Head.forward;
            look.y = 0f;
            Vector3 ahead = head + look.normalized * 5f;
            yield return Turned(() => _app.Conductor.SubmitAudio(Recording()), Second, patience);
            if (_failed != null) yield break;
            string told = Told("put a barrel in front of me");
            Expect(told != null, Second, "the model was never asked about what was said");
            Expect(told != null && told.Contains("holding scanner in the right hand"), Second, "the model was not told what is held");
            if (Expect(Stands("barrel"), Second, "there is no barrel"))
            {
                Vector3 off = Where("barrel") - ahead;
                off.y = 0f;
                Expect(off.magnitude < 1.5f, Second, "the barrel is at " + Where("barrel") + ", not in front of the user at " + ahead);
            }
            if (_failed != null) yield break;

            const string Third = "restore and retry";
            int port = new Uri(_live.Url).Port;
            _live.Stop();       // what it remembered goes with it
            _live.Start();
            yield return Await(() => _live.Up, Third, "it did not start again", 60f);
            if (_failed != null) yield break;
            Expect(new Uri(_live.Url).Port == port, Third, "it is not where it was");
            float crate = Size("crate"), tower = Size("tower");
            int rowsBefore = Turns.Count;
            yield return Turned(() => _app.Conductor.SubmitText("make the crate bigger"), Third, patience);
            if (_failed != null) yield break;
            Expect(Count(_live.Log, "\"POST /v1/turn HTTP/1.1\" 409") == 1, Third, "the turn was not turned away exactly once:\n" + _live.Tail());
            Expect(Count(_live.Log, "\"POST /v1/session/restore HTTP/1.1\" 204") == 1, Third, "the place was not restored exactly once:\n" + _live.Tail());
            told = Told("make the crate bigger");
            Expect(told != null && told.Contains("crate") && told.Contains("barrel") && told.Contains("tower"), Third, "the server does not know the place again");
            Traced(Third);

            const string Fourth = "follow-up edit";
            if (_failed != null) yield break;
            Expect(Stands("crate") && Size("crate") > crate * 1.5f, Fourth, "the crate is no bigger");
            Expect(Stands("tower") && Mathf.Approximately(Size("tower"), tower), Fourth, "the lighthouse changed size");
        }

        /// <summary>The last turn is one request in both logs, under one name, sent twice and ending once (#272).</summary>
        void Traced(string stage)
        {
            var sent = new List<Dictionary<string, object>>();
            var ended = new List<Dictionary<string, object>>();
            using (var file = new FileStream(SessionLog.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(file))
                for (string line = reader.ReadLine(); line != null; line = reader.ReadLine())
                {
                    var entry = MiniJson.ParseObject(line);
                    if ((string)entry["kind"] == "send" && entry.ContainsKey("turn")) sent.Add(entry);
                    if ((string)entry["kind"] == "played") ended.Add(entry);
                }
            if (!Expect(sent.Count >= 2 && ended.Count > 0, stage, "the session log does not have the turn")) return;
            var again = sent[sent.Count - 1];
            string request = again["request"] as string;
            Expect(!string.IsNullOrEmpty(request) && request == sent[sent.Count - 2]["request"] as string, stage, "the two attempts are not under one name");
            Expect(Convert.ToInt32(sent[sent.Count - 2]["attempt"]) == 1 && Convert.ToInt32(again["attempt"]) == 2, stage, "the attempts are not numbered 1 and 2");
            Expect(ended.FindAll(e => e["request"] as string == request).Count == 1 && (string)ended[ended.Count - 1]["outcome"] == "world_changed", stage, "it did not end once, having changed the place");
            Expect(Count(_live.Log, "request " + request + " attempt 1") == 1 && Count(_live.Log, "place restored for request " + request) == 1
                && Count(_live.Log, "\"request\":\"" + request + "\",\"attempt\":2") == 1, stage, "the server's log does not follow it:\n" + _live.Tail());
        }

        /// <summary>What the director was told the last time it was asked about these words.</summary>
        string Told(string said)
        {
            string told = null;
            foreach (var call in _live.Heard())
                if ((string)call["who"] == "director" && ((string)call["content"]).Contains("USER SAYS: \"" + said + "\"")) told = (string)call["content"];
            return told;
        }

        [UnityTest, Timeout(600000)]
        public IEnumerator AConversationWithTheRealServerBuildsChangesAndSurvivesItsForgetting()
        {
            _live.Script(Script());
            yield return Converse();
            Assert.IsNull(_failed);
            int pid = _live.Pid;
            _live.Stop();
            Assert.IsFalse(LiveServer.Running(pid), "the server is still running");
        }

        /// <summary>The check is not one that cannot fail: the model is made to change the wrong thing.</summary>
        [UnityTest, Timeout(600000)]
        public IEnumerator AWrongOutcomeIsFoundAndTheStageNamed()
        {
            _live.Script(Script(lastTarget: "tower"));
            yield return Converse();
            StringAssert.StartsWith("follow-up edit: the crate is no bigger", _failed);
        }

        [UnityTest, Timeout(600000)]
        public IEnumerator ALateReplyIsFoundAndTheServerIsStillStopped()
        {
            _live.Script(Script(firstDelay: 60f));
            yield return Converse(patience: 6f);
            StringAssert.StartsWith("first build: no reply within 6 s", _failed);
            int pid = _live.Pid;
            Assert.IsTrue(LiveServer.Running(pid), "precondition");
            _live.Stop();
            Assert.IsFalse(LiveServer.Running(pid), "the server is still running");
        }
    }
}
