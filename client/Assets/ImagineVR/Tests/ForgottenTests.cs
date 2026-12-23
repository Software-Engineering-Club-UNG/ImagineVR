using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// A server that was restarted, or not spoken to for too long, does not know the place any more (#85): it is told
    /// of what stands here and asked the same thing once more, once, and nothing here is touched if that fails.
    /// </summary>
    public sealed class ForgottenTests
    {
        const string Green = "{\"op\":\"modify\",\"id\":\"tower\",\"tint\":\"#00FF00\"}\n{\"op\":\"say\",\"text\":\"painted\"}\n{\"op\":\"done\",\"outcome\":\"world_changed\"}\n";

        GameObject _head, _root, _app;
        World _world;
        Terminal _terminal;
        TurnClient _client;
        Conductor _conductor;
        Saves _saves;
        FakeServer _server;
        string _folder;
        readonly HashSet<string> _known = new HashSet<string>();
        volatile int _restoring;            // what a place told to it is answered: 0 leaves it waiting
        volatile bool _older, _hopeless;    // a server from before it could say so; one that forgets as soon as it is told

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = 1f / 72f;
            _folder = Path.Combine(Application.temporaryCachePath, "forgotten-test-" + Guid.NewGuid().ToString("N"));
            _known.Clear();
            _restoring = 204;
            _older = _hopeless = false;
            _server = new FakeServer { Auto = Answer };
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _terminal = new GameObject("TestTerminal").AddComponent<Terminal>();
            _terminal.transform.SetParent(_root.transform, false);
            _terminal.Build(null, _head.transform);
            _app = new GameObject("TestApp");
            _client = _app.AddComponent<TurnClient>();
            _client.Settings = ScriptableObject.CreateInstance<ImagineSettings>();
            _client.Settings.ServerUrl = _server.Url;
            _client.RetryFirst = 60f;       // by itself only where a test says so
            _conductor = _app.AddComponent<Conductor>();
            _conductor.World = _world;
            _conductor.Terminal = _terminal;
            _conductor.Client = _client;
            _saves = _app.AddComponent<Saves>();
            _saves.Init(_world, _client, _folder);
            _conductor.Saves = _saves;
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_app);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            _server.Dispose();
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        /// <summary>As imagine/main.py answers. On the server's thread.</summary>
        void Answer(FakeServer.Request r)
        {
            lock (_known)
            {
                string session = Session(r);
                switch (r.Path)
                {
                    case "/v1/turn":
                        if (!_older && !_known.Contains(session) && r.Header("X-Session-Expected") != null) { r.Answer(409, "{\"message\":\"this server does not know the place you are in\"}"); return; }
                        _known.Add(session);
                        r.Answer(200, Green);
                        return;
                    case "/v1/session/restore":
                        if (_restoring == 0) return;
                        if (_restoring == 204 && !_hopeless) _known.Add(session);
                        r.Answer(_restoring);
                        return;
                    default: r.Answer(204); return;
                }
            }
        }

        void Restart() { lock (_known) _known.Clear(); }

        List<FakeServer.Request> Turns => _server.To("/v1/turn");
        List<FakeServer.Request> Restores => _server.To("/v1/session/restore");
        static string Session(FakeServer.Request r) => r.Header("X-Session-Id");

        static IEnumerator Until(Func<bool> met, string what)
        {
            float end = Time.realtimeSinceStartup + 8f;
            while (!met())
            {
                Assert.Less(Time.realtimeSinceStartup, end, "waited too long for " + what);
                yield return null;
            }
        }

        static IEnumerator Wait(float seconds) { for (float end = Time.realtimeSinceStartup + seconds; Time.realtimeSinceStartup < end;) yield return null; }

        IEnumerator Over() { yield return Until(() => !_conductor.Busy, "the turn to be over"); }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
            _saves.Record(s);
        }

        /// <summary>A place the server knows, and what the user has done in it since.</summary>
        IEnumerator Built()
        {
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"var\",\"name\":\"gems\",\"value\":0}");
            Play("{\"op\":\"spawn\",\"id\":\"tower\",\"asset\":\"rock\",\"at\":[0,0,8]}");
            _world.Play.Set("gems", 7.0);
            lock (_known) _known.Add(_client.SessionId);
            yield return null;
        }

        void Stands()
        {
            Assert.IsNotNull(_world.Objects.Get("tower"));
            Assert.AreEqual(7.0, _world.Play.Number("gems"), "what they have done is not undone");
        }

        bool Printed(string text)
        {
            var all = new StringBuilder();
            foreach (var row in _terminal.GetComponentsInChildren<TMPro.TextMeshPro>(true)) if (row.name.StartsWith("Row")) all.Insert(0, row.text + " ");
            return Regex.Replace(Regex.Replace(all.ToString(), "<[^>]*>", ""), "\\s+", " ").Contains(text);
        }

        [UnityTest]
        public IEnumerator APlaceTheServerForgotIsToldAndTheSameThingAskedOnceMore([Values("typed", "spoken", "story")] string how)
        {
            yield return Built();
            string before = _client.SessionId;
            Restart();
            if (how == "typed") _conductor.SubmitText("paint the tower green");
            else if (how == "spoken") _conductor.SubmitAudio(Encoding.ASCII.GetBytes("RIFF what they said"));
            else _conductor.SubmitEvent("the gate has fallen");
            yield return Until(() => Turns.Count > 0, "the turn");
            yield return Over();
            yield return Wait(0.3f);

            Assert.AreEqual(2, Turns.Count, "turned away, and then asked once");
            Assert.AreEqual(Turns[0].Body, Turns[1].Body, "without their saying it again");
            Assert.AreEqual(Turns[0].Header("Content-Type"), Turns[1].Header("Content-Type"));
            Assert.AreEqual(1, Restores.Count);
            StringAssert.Contains("\"tower\"", Restores[0].Body);
            Assert.AreEqual(Session(Restores[0]), Session(Turns[1]));
            Assert.AreNotEqual(before, Session(Turns[1]));
            Assert.AreEqual(Session(Turns[1]), _client.SessionId);
            Assert.AreEqual(RestoreState.InStep, _client.Restored);
            Stands();
            StringAssert.Contains("#00FF00", _saves.ForServer(), "and it was done");
            yield return Until(() => !_terminal.Printing, "the typing");
            Assert.IsFalse(Printed("went wrong"));
            Assert.AreEqual(how != "story", Printed("not what was said before"), "a story has nobody to tell");

            _conductor.SubmitText("and now?");
            yield return Until(() => Turns.Count == 3, "the next turn");
            yield return Over();
            yield return Until(() => !_terminal.Printing, "the typing");
            Assert.AreEqual(1, Restores.Count);
            Assert.IsTrue(Printed("not what was said before"), "so it is said when there is");
        }

        [UnityTest]
        public IEnumerator AServerThatForgetsAgainAtOnceIsNotAskedForEver()
        {
            yield return Built();
            Restart();
            _hopeless = true;
            for (int asked = 1; asked <= 2; asked++)
            {
                _conductor.SubmitText("paint the tower green");
                yield return Until(() => Turns.Count == 2 * asked, "both tries");
                yield return Over();
                yield return Wait(0.4f);
                Assert.AreEqual(2 * asked, Turns.Count);
                Assert.AreEqual(asked, Restores.Count);
                Assert.IsTrue(Printed("say it again"), "how to go on");
                Stands();
            }
            _hopeless = false;
            _conductor.SubmitText("paint the tower green");
            yield return Until(() => Turns.Count == 6, "the turn");
            yield return Over();
            StringAssert.Contains("#00FF00", _saves.ForServer());
        }

        [UnityTest]
        public IEnumerator WhatCannotBeRestoredIsGivenBackAndNothingHereIsTouched()
        {
            yield return Built();
            Restart();
            _restoring = 500;
            _conductor.SubmitText("paint the tower green");
            yield return Until(() => Restores.Count == 1, "the server to be told");
            yield return Over();
            yield return Wait(0.3f);
            Assert.AreEqual(1, Turns.Count, "it is not asked while it does not know");
            Assert.AreEqual(1, Restores.Count);
            Assert.AreEqual(RestoreState.Behind, _client.Restored);
            Assert.IsTrue(Printed("was not sent") && Printed("say it again"));
            Stands();
            StringAssert.DoesNotContain("#00FF00", _saves.ForServer());

            _restoring = 204;
            _conductor.SubmitText("paint the tower green");
            yield return Until(() => Turns.Count == 2, "the turn");
            yield return Over();
            Assert.AreEqual(2, Restores.Count);
            StringAssert.Contains("#00FF00", _saves.ForServer());
            Stands();
        }

        [UnityTest]
        public IEnumerator NothingIsExpectedOfTheServerInAPlaceWithNothingInIt([Values("new", "started over", "cleared by asking")] string which)
        {
            if (which != "new")
            {
                yield return Built();
                if (which == "started over") { _conductor.Abort(); _client.NewSession(); _world.ResetEverything(0f); }
                else Play("{\"op\":\"clear\",\"everything\":true}");
            }
            Restart();
            _conductor.SubmitText("a beach");
            yield return Until(() => Turns.Count == 1, "the turn");
            yield return Over();
            yield return Wait(0.2f);
            Assert.IsNull(Turns[0].Header("X-Session-Expected"));
            Assert.AreEqual(1, Turns.Count);
            Assert.AreEqual(0, Restores.Count, "the place that was left does not come back");
        }

        [UnityTest]
        public IEnumerator StartingOverWhileItIsToldLeavesNothingToAsk()
        {
            yield return Built();
            Restart();
            _restoring = 0;
            _conductor.SubmitText("paint the tower green");
            yield return Until(() => Restores.Count == 1, "the server to be told");
            _conductor.Abort();
            string fresh = _client.NewSession() != null ? _client.SessionId : null;
            _world.ResetEverything(0f);
            Restores[0].Answer(204);
            yield return Wait(0.3f);
            Assert.AreEqual(1, Turns.Count);
            Assert.AreEqual(fresh, _client.SessionId);
            Assert.AreEqual(RestoreState.InStep, _client.Restored);
        }

        [UnityTest]
        public IEnumerator AnOlderServerIsTalkedToAsItWas()
        {
            _older = true;
            yield return Built();
            Restart();
            _conductor.SubmitText("paint the tower green");
            yield return Until(() => Turns.Count == 1, "the turn");
            yield return Over();
            yield return Wait(0.2f);
            Assert.AreEqual(1, Turns.Count);
            Assert.AreEqual(0, Restores.Count);
            StringAssert.Contains("#00FF00", _saves.ForServer());
            Assert.IsFalse(Printed("not what was said before"));
        }
    }
}
