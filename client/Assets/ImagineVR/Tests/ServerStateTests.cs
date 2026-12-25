using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>What the terminal says about the server: whether something asked now would be built, and what to do if not (#55).</summary>
    public sealed class ServerStateTests
    {
        const string Secret = "sekrit-token-value";

        GameObject _holder;
        ImagineApp _app;
        FakeServer _server;
        string _data, _dataBefore;
        volatile bool _down, _refuse, _noModel;

        [SetUp]
        public void SetUp()
        {
            Sfx.Init(null);      // kept outside the app, which is destroyed after each test
            _down = _refuse = _noModel = _slow = _lost = false;
            _server = new FakeServer
            {
                Auto = r =>
                {
                    if (_slow && r.Path == "/v1/health" || r.Path == "/v1/turn") return;      // the test answers these
                    if (_down) r.Answer(503);
                    else if (r.Path == "/v1/session/restore" && (_refuse || _lost)) r.Answer(_refuse ? 401 : 500);
                    else if (r.Path == "/v1/health") r.Answer(200, "{\"ok\":true,\"model\":\"" + (_noModel ? "offline" : "anthropic/claude-sonnet-4.5") + "\"}");
                    else if (r.Path == "/v1/speak") r.Answer(_refuse ? 401 : 400, "{\"message\":\"no\"}");
                    else r.Answer(204);
                }
            };
            ImagineApp.Quiet = true;
            // the app rotates the autosave and prunes the session logs as it starts: never the developer's own
            _dataBefore = ImagineApp.DataFolder;
            _data = Path.Combine(Path.GetTempPath(), "imaginevr-server-tests-" + Guid.NewGuid().ToString("N"));
            ImagineApp.DataFolder = _data;
            _holder = new GameObject("App");
            _app = _holder.AddComponent<ImagineApp>();
            StringAssert.StartsWith(_data, SessionLog.Path);
            _app.Client.Settings.ServerUrl = _server.Url;
            _app.Client.Settings.AppToken = Secret;
            _app.RecheckSeconds = 0.05f;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_holder);
            ImagineApp.DataFolder = _dataBefore;
            if (Directory.Exists(_data)) Directory.Delete(_data, true);
            ImagineApp.Quiet = false;
            _server.Dispose();
        }

        IEnumerator Until(Func<bool> met, string what)
        {
            float end = Time.realtimeSinceStartup + 8f;
            while (!met())
            {
                Assert.Less(Time.realtimeSinceStartup, end, "waited too long for " + what + "; it is " + _app.Server);
                yield return null;
            }
        }

        TextMeshPro Named(string name)
        {
            foreach (var text in _app.Terminal.GetComponentsInChildren<TextMeshPro>(true)) if (text.name == name) return text;
            Assert.Fail(name);
            return null;
        }

        /// <summary>Everything in the scrollback, oldest first, as one line of plain text.</summary>
        string Printed()
        {
            var all = new System.Text.StringBuilder();
            foreach (var row in _app.Terminal.GetComponentsInChildren<TextMeshPro>(true)) if (row.name.StartsWith("Row")) all.Insert(0, row.text + " ");
            return Regex.Replace(Regex.Replace(all.ToString(), "<[^>]*>", ""), "\\s+", " ");
        }

        static float Wide(TextMeshPro text) => text.GetPreferredValues(text.text).x;

        /// <summary>Waits for the words to be typed, then measures them against the window they are in.</summary>
        IEnumerator Shows(params string[] said)
        {
            yield return Until(() => !_app.Terminal.Printing, "the typing");
            yield return null;
            yield return null;
            string printed = Printed();
            foreach (string s in said) StringAssert.Contains(s, printed);
            StringAssert.DoesNotContain(Secret, printed);
            // the window is 1.62 m wide, with 0.05 m margins and a 0.08 m strip of tools down the left
            foreach (var row in _app.Terminal.GetComponentsInChildren<TextMeshPro>(true))
                if (row.name.StartsWith("Row") && row.text.Length > 0) Assert.LessOrEqual(Wide(row), 1.44f, row.text);
            Assert.LessOrEqual(Wide(Named("Title")) + Wide(Named("TitleRight")), 1.52f, "the title bar");
            Assert.LessOrEqual(Wide(Named("Status")) + Wide(Named("Hint")), 1.44f, "the status line");
        }

        static string Plain(TextMeshPro text) => Regex.Replace(text.text, "<[^>]*>", "");

        [UnityTest]
        public IEnumerator ReadyAndNotReadyAreToldApartAndAWarningLiftsByItself()
        {
            yield return null;
            _noModel = true;
            _app.StartCoroutine(_app.WatchServer());
            yield return Until(() => _app.Server == ServerState.NoModel, "no model");
            yield return Shows("has no model, so nothing can be built", "OPENROUTER_API_KEY");
            StringAssert.Contains("No model", Plain(Named("Status")));
            StringAssert.DoesNotContain("online. model", Printed());

            // the scene is not touched by anything that follows
            Assert.IsTrue(Statement.TryParse("{\"op\":\"spawn\",\"id\":\"kept\",\"asset\":\"knight\"}", out Statement spawn));
            _app.World.Apply(spawn);

            _noModel = false;
            _refuse = true;
            yield return Until(() => _app.Server == ServerState.TokenRejected, "the token");
            yield return Shows("refused this app's token", "imagine.json", "restart the app");
            StringAssert.Contains("Token refused", Plain(Named("Status")));

            _refuse = false;
            yield return Until(() => _app.Server == ServerState.Ready, "ready");
            yield return Shows("connected again: ready to build. model claude-sonnet-4.5");
            StringAssert.Contains("Ready", Plain(Named("Status")));
            StringAssert.Contains("claude-sonnet-4.5", Plain(Named("TitleRight")));

            _down = true;
            yield return Until(() => _app.Server == ServerState.Unreachable, "the server to go");
            yield return Shows("cannot be reached. What is built stays", "check the wifi");
            StringAssert.Contains("No server", Plain(Named("Status")));
            StringAssert.DoesNotContain("hold X", Printed());

            _down = false;
            yield return Until(() => _app.Server == ServerState.Ready, "ready again");
            yield return Shows();
            StringAssert.Contains("Ready", Plain(Named("Status")));
            Assert.IsNotNull(_app.World.Objects.Get("kept"));
            Assert.AreEqual(0, _server.To("/v1/session/reset").Count, "never made to forget");
        }

        volatile bool _slow, _lost;     // the first question is left waiting; or a place told to the server does not get there

        /// <summary>The place has been put up by the headset itself, as a load does it.</summary>
        void PutUp(string id)
        {
            Assert.IsTrue(Statement.TryParse("{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"knight\"}", out Statement spawn));
            _app.World.Apply(spawn);
            _app.Saves.Record(spawn);
            _app.Client.Restore();
        }

        [UnityTest]
        public IEnumerator APlaceTheServerHasNotGotIsSaidAndTheWarningLiftsOnceItHas()
        {
            yield return null;
            _app.StartCoroutine(_app.WatchServer());
            yield return Until(() => _app.Server == ServerState.Ready, "ready");

            // the server is well, and only does not take the place
            _app.Client.RetryFirst = _app.Client.RetryMost = 0.5f;
            _lost = true;
            PutUp("kept");
            yield return Until(() => _server.To("/v1/session/restore").Count == 3, "it to be tried again");
            yield return Shows("the server has not got this place", "What is here stays", "ask for something to try at once");
            StringAssert.Contains("Server behind", Plain(Named("Status")));
            Assert.AreEqual(1, Regex.Matches(Printed(), "has not got this place").Count, "said once, however often it is tried");
            _lost = false;
            yield return Until(() => _app.Client.Restored == RestoreState.InStep, "the server to have it");
            yield return Shows("the server has this place now");
            StringAssert.Contains("Ready", Plain(Named("Status")));

            // it is behind because the token is refused: that is not tried again until the token is taken
            _refuse = true;
            _app.Client.Restore();
            yield return Until(() => _app.Server == ServerState.TokenRejected, "the token");
            yield return Shows("refused this app's token");
            StringAssert.Contains("Token refused", Plain(Named("Status")), "what has to be put right first");
            int tried = _server.To("/v1/session/restore").Count;
            _refuse = false;
            yield return Until(() => _app.Client.Restored == RestoreState.InStep, "the server to have it");
            Assert.AreEqual(tried + 1, _server.To("/v1/session/restore").Count);
            yield return Shows();
            StringAssert.Contains("Ready", Plain(Named("Status")));
            Assert.IsNotNull(_app.World.Objects.Get("kept"));
        }

        [UnityTest]
        public IEnumerator APlacePutUpBeforeTheServerWasFoundIsNotForgottenByIt()
        {
            yield return null;
            _slow = true;
            _app.StartCoroutine(_app.WatchServer());
            yield return Until(() => _server.To("/v1/health").Count == 1, "the first question");
            PutUp("kept");
            yield return Until(() => _app.Client.Restored == RestoreState.InStep, "the server to have it");
            _slow = false;
            _server.To("/v1/health")[0].Answer(200, "{\"ok\":true,\"model\":\"m\"}");
            yield return Until(() => _app.Server == ServerState.Ready, "ready");
            for (float end = Time.realtimeSinceStartup + 0.3f; Time.realtimeSinceStartup < end;) yield return null;
            foreach (FakeServer.Request r in _server.To("/v1/session/reset")) Assert.AreNotEqual(_app.Client.SessionId, r.Header("X-Session-Id"));
        }

        const string Done = "{\"op\":\"done\",\"outcome\":\"talked\"}\n";

        List<FakeServer.Request> Turns => _server.To("/v1/turn");

        /// <summary>Asks for something, answers it, and hands back what was sent.</summary>
        IEnumerator Asked(string text, string reply, Action<FakeServer.Request> sent)
        {
            int before = Turns.Count;
            _app.Conductor.SubmitText(text);
            yield return Until(() => Turns.Count == before + 1, "'" + text + "' to be sent");
            StringAssert.Contains(text, Turns[before].Body);
            Turns[before].Answer(200, reply + Done);
            yield return Until(() => !_app.Conductor.Busy, "the answer to '" + text + "'");
            sent(Turns[before]);
        }

        /// <summary>The first question about the server's health is answered at last, and the app has gone on from there to ask the next one.</summary>
        IEnumerator HealthComesLate()
        {
            Assert.AreEqual(ServerState.Unchecked, _app.Server);
            _slow = false;
            _server.To("/v1/health")[0].Answer(200, "{\"ok\":true,\"model\":\"m\"}");
            yield return Until(() => _server.To("/v1/health").Count >= 2, "the next check");
            Assert.AreEqual(ServerState.Ready, _app.Server);
        }

        /// <summary>What is said, or built, while the app is still finding out about the server is not lost when it has (#181).</summary>
        [UnityTest]
        public IEnumerator TheFirstConversationIsKeptWhenTheFirstCheckIsAnsweredLate([Values(false, true)] bool builds)
        {
            yield return null;
            _slow = true;
            _app.StartCoroutine(_app.WatchServer());
            yield return Until(() => _server.To("/v1/health").Count == 1, "the first question");
            FakeServer.Request first = null, second = null;
            yield return Asked("my name is Ann", builds ? "{\"op\":\"spawn\",\"id\":\"kept\",\"asset\":\"knight\"}\n" : "{\"op\":\"say\",\"text\":\"hello Ann\"}\n", r => first = r);

            yield return HealthComesLate();
            Assert.AreEqual(0, _server.To("/v1/session/reset").Count, "the server was not told to forget it");
            yield return Asked("what is my name", "", r => second = r);
            Assert.AreEqual(first.Header("X-Session-Id"), second.Header("X-Session-Id"), "it is the same conversation");
            Assert.AreEqual(builds ? "yes" : null, second.Header("X-Session-Expected"));
            Assert.AreEqual(0, _server.To("/v1/session/restore").Count, "and nothing had to be told again");
            Assert.AreEqual(builds, _app.World.Objects.Get("kept") != null);
        }

        /// <summary>Claude thinks before it builds and may take ten minutes: the server says so with each `status`, and then that is the clock (#325).</summary>
        [UnityTest]
        public IEnumerator WhoeverSaysHowLongItMayTakeIsGivenThatLongAndNoLonger([Values(false, true)] bool says)
        {
            yield return null;
            ImagineSettings settings = _app.Client.Settings;
            (settings.TotalTimeout, settings.AfterItsTime) = (0.7f, 0.5f);
            _app.Conductor.SubmitText("a castle");
            yield return Until(() => Turns.Count == 1, "the castle to be asked for");
            float asked = Time.realtimeSinceStartup;
            Turns[0].Send("{\"op\":\"status\",\"state\":\"" + (says ? "waiting\",\"by\":\"claude\",\"at_most\":1.5" : "thinking\"") + "}\n");
            yield return Until(() => _app.Terminal.State == TerminalState.Thinking, "that it is under way");
            yield return Until(() => _app.Terminal.State == TerminalState.Problem || Time.realtimeSinceStartup - asked > 1.3f, "either");
            Assert.AreEqual(says ? TerminalState.Thinking : TerminalState.Problem, _app.Terminal.State);
            Assert.AreEqual(says, Shown().Contains("Waiting for Claude"), Shown());
            yield return Until(() => _app.Terminal.State == TerminalState.Problem, "the end of the patience");
            if (says) Assert.That(Time.realtimeSinceStartup - asked, Is.InRange(1.8f, 4f));
        }

        string Shown() => string.Join("\n", _app.Terminal.GetComponentsInChildren<TMP_Text>(true).Select(each => each.text));

        /// <summary>A turn that is still being answered when the check comes through is not cut off, nor forgotten.</summary>
        [UnityTest]
        public IEnumerator ABuildUnderWayWhenTheFirstCheckIsAnsweredGoesOn()
        {
            yield return null;
            _slow = true;
            _app.StartCoroutine(_app.WatchServer());
            yield return Until(() => _server.To("/v1/health").Count == 1, "the first question");
            _app.Conductor.SubmitText("a castle");
            yield return Until(() => Turns.Count == 1, "the castle to be asked for");
            Turns[0].Send("{\"op\":\"spawn\",\"id\":\"one\",\"asset\":\"knight\"}\n");
            yield return Until(() => _app.World.Objects.Get("one") != null, "the first of it");
            yield return HealthComesLate();
            Turns[0].Answer(200, "{\"op\":\"spawn\",\"id\":\"two\",\"asset\":\"knight\"}\n" + Done);
            yield return Until(() => !_app.Conductor.Busy, "the rest of it");
            Assert.IsNotNull(_app.World.Objects.Get("two"));
            Assert.IsFalse(Turns[0].HungUp);
            Assert.AreEqual(0, _server.To("/v1/session/reset").Count);
            Assert.AreEqual(0, _server.To("/v1/session/restore").Count);
        }

        [UnityTest]
        public IEnumerator StartingOverMeetsTheServerAfreshAndTheChecksAfterItForgetNothing([Values(false, true)] bool beforeTheFirstCheck)
        {
            yield return null;
            _slow = true;
            _app.StartCoroutine(_app.WatchServer());
            yield return Until(() => _server.To("/v1/health").Count == 1, "the first question");
            FakeServer.Request old = null, fresh = null, later = null;
            yield return Asked("my name is Ann", "", r => old = r);
            if (beforeTheFirstCheck) _app.ResetEverything("test");
            yield return HealthComesLate();
            if (!beforeTheFirstCheck) _app.ResetEverything("test");
            yield return Asked("hello", "", r => fresh = r);
            string session = fresh.Header("X-Session-Id");
            Assert.AreNotEqual(old.Header("X-Session-Id"), session, "a clean conversation");

            int checks = _server.To("/v1/health").Count;
            yield return Until(() => _server.To("/v1/health").Count >= checks + 2, "more checks");
            yield return Asked("and again", "", r => later = r);
            Assert.AreEqual(session, later.Header("X-Session-Id"));
            foreach (FakeServer.Request r in _server.To("/v1/session/reset")) Assert.AreEqual(old.Header("X-Session-Id"), r.Header("X-Session-Id"), "only the old one is forgotten");
            Assert.AreEqual(beforeTheFirstCheck ? 0 : 1, _server.To("/v1/session/reset").Count);
        }

        [UnityTest]
        public IEnumerator AServerNotThereWhenTheAppStartsIsFoundLater()
        {
            yield return null;
            _down = true;
            _app.StartCoroutine(_app.WatchServer());
            yield return Until(() => _app.Server == ServerState.Unreachable, "unreachable");
            yield return Shows("no server at that address", "tried again by itself");
            Assert.IsFalse(_app.Online);

            _down = false;
            yield return Until(() => _app.Server == ServerState.Ready, "ready");
            Assert.IsTrue(_app.Online);
            yield return Shows("connected again: ready to build");
            Assert.AreEqual(0, _server.To("/v1/session/reset").Count);
        }
    }
}
