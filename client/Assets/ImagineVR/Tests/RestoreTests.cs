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
    /// The server's half of a loaded place (#61): until it has been told of it, nothing is asked of it,
    /// the place stands and can be played, and nothing that answers late puts another place in its memory.
    /// </summary>
    public sealed class RestoreTests
    {
        const string Done = "{\"op\":\"done\",\"outcome\":\"talked\"}\n";

        GameObject _head, _root, _app;
        World _world;
        Terminal _terminal;
        TurnClient _client;
        Conductor _conductor;
        Saves _saves;
        FakeServer _server;
        string _folder;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = 1f / 72f;
            _folder = Path.Combine(Application.temporaryCachePath, "restore-test-" + Guid.NewGuid().ToString("N"));
            _server = new FakeServer { Auto = r => { if (r.Path == "/v1/session/reset") r.Answer(204); } };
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

        static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        /// <summary>Real time, and enough frames in it for anything on its way to arrive.</summary>
        static IEnumerator Wait(float seconds) { for (float end = Time.realtimeSinceStartup + seconds; Time.realtimeSinceStartup < end;) yield return null; }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
            _saves.Record(s);
        }

        void Build(string id)
        {
            _world.ResetEverything(0f);
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"var\",\"name\":\"gems\",\"value\":7}");
            Play("{\"op\":\"spawn\",\"id\":\"tower_" + id + "\",\"asset\":\"rock\",\"at\":[0,0,8]}");
        }

        /// <summary>Two saved places, b and c, and the user in a third, which the server knows.</summary>
        void Places()
        {
            foreach (string id in new[] { "b", "c" })
            {
                Build(id);
                Assert.IsTrue(_saves.Save(id));
                _saves.Flush();
            }
            Build("a");
        }

        IEnumerator Load(string name)
        {
            int before = Restores.Count;
            Assert.IsTrue(_saves.Load(name));
            yield return Until(() => Restores.Count == before + 1, "the server to be told");
        }

        void Stands(string id)
        {
            Assert.IsFalse(_saves.Loading);
            foreach (string other in new[] { "a", "b", "c" })
                Assert.AreEqual(other == id, _world.Objects.Get("tower_" + other) != null, "the tower of " + other);
            Assert.AreEqual(7.0, _world.Play.Number("gems"));
        }

        bool Printed(string text)
        {
            var all = new StringBuilder();
            foreach (var row in _terminal.GetComponentsInChildren<TMPro.TextMeshPro>(true)) if (row.name.StartsWith("Row")) all.Insert(0, row.text + " ");
            return Regex.Replace(Regex.Replace(all.ToString(), "<[^>]*>", ""), "\\s+", " ").Contains(text);
        }

        // (0 is no answer at all, until long after it was given up on)
        [UnityTest]
        public IEnumerator AnEditWaitsUntilTheServerHasThePlaceAndIsThenSentOnce([Values(500, 401, 0)] int status)
        {
            Places();
            if (status == 0) _client.RestoreTimeout = 1;
            yield return Load("b");
            FakeServer.Request first = Restores[0];
            if (status != 0) first.Answer(status, "{}");
            yield return Until(() => !_saves.Loading, "the load");
            yield return Wait(0.2f);
            yield return Until(() => _client.Restored != RestoreState.Telling, "the telling to fail");
            Stands("b");

            _client.RestoreTimeout = 20;
            _conductor.SubmitText("paint the tower red");
            yield return Until(() => Restores.Count == 2 || Turns.Count > 0, "it to be told again, as something was asked");
            yield return Wait(0.2f);
            Assert.AreEqual(0, Turns.Count, "asked while the server remembers another place");
            Assert.AreEqual(2, Restores.Count);
            Assert.AreEqual(RestoreState.Telling, _client.Restored);
            first.Answer(204);      // it was slow, and not lost: what it has now is a conversation nobody is in
            yield return Wait(0.2f);
            Assert.AreEqual(0, Turns.Count, "an answer to a telling that was given up on counts for nothing");

            StringAssert.Contains("tower_b", Restores[1].Body);
            StringAssert.DoesNotContain("tower_a", Restores[1].Body);
            Restores[1].Answer(204);
            yield return Until(() => Turns.Count == 1, "the edit");
            StringAssert.Contains("paint the tower red", Turns[0].Body);
            Assert.AreEqual(Session(Restores[1]), Session(Turns[0]), "it is asked of what was just told");
            Assert.AreNotEqual(Session(first), Session(Turns[0]));
            Turns[0].Answer(200, Done);
            yield return Until(() => !_conductor.Busy, "the edit to finish");
            yield return Wait(0.2f);
            Assert.AreEqual(1, Turns.Count, "sent once");
            Assert.AreEqual(2, Restores.Count);
            Assert.AreEqual(RestoreState.InStep, _client.Restored);
            Stands("b");
        }

        [UnityTest]
        public IEnumerator WhatCannotBeAskedYetIsGivenBackAndNotSentLater([Values(false, true)] bool story)
        {
            Places();
            yield return Load("b");
            Restores[0].Answer(500);
            yield return Until(() => !_saves.Loading, "the load");
            yield return Wait(0.2f);

            if (story) _conductor.SubmitEvent("the gate has fallen"); else _conductor.SubmitText("paint the tower red");
            yield return Until(() => Restores.Count == 2 || Turns.Count > 0, "another try");
            Assert.AreEqual(0, Turns.Count);
            Restores[1].Answer(500);
            yield return Until(() => !_conductor.Busy, "the turn to be given up");
            yield return Until(() => Printed("was not sent"), "the user to be told");
            Assert.AreEqual(RestoreState.Behind, _client.Restored);
            Stands("b");

            if (story) _conductor.SubmitEvent("the gate stands again"); else _conductor.SubmitText("paint it blue");
            yield return Until(() => Restores.Count == 3, "a third try");
            Restores[2].Answer(204);
            yield return Until(() => Turns.Count == 1, "the turn");
            StringAssert.Contains(story ? "stands again" : "blue", Turns[0].Body);
            Turns[0].Answer(200, Done);
            yield return Until(() => !_conductor.Busy, "the turn to finish");
            yield return Wait(0.2f);
            Assert.AreEqual(1, Turns.Count);
        }

        [UnityTest]
        public IEnumerator ItIsTriedAgainByItselfWithThePlaceAsItIsByThen()
        {
            Places();
            _client.RetryFirst = 0.15f;
            _client.RetryMost = 0.4f;
            bool down = true;
            var at = new List<float>();
            _server.Auto = r =>
            {
                if (r.Path != "/v1/session/restore") { r.Answer(204); return; }
                lock (at) at.Add(System.Diagnostics.Stopwatch.GetTimestamp() / (float)System.Diagnostics.Stopwatch.Frequency);
                r.Answer(down ? 503 : 204);
            };
            yield return Load("b");
            yield return Until(() => !_saves.Loading, "the load");
            Play("{\"op\":\"spawn\",\"id\":\"since\",\"asset\":\"rock\",\"at\":[3,0,8]}");
            yield return Until(() => Restores.Count >= 5, "it to be tried again and again");
            Assert.AreEqual(RestoreState.InStep == _client.Restored, false);
            down = false;
            yield return Until(() => _client.Restored == RestoreState.InStep, "the server to have it");
            int told = Restores.Count;
            StringAssert.Contains("tower_b", Restores[told - 1].Body);
            StringAssert.Contains("since", Restores[told - 1].Body);
            Assert.AreEqual(Session(Restores[told - 1]), _client.SessionId);
            yield return Wait(0.6f);
            Assert.AreEqual(told, Restores.Count, "told, and left at that");
            lock (at) Assert.Greater(at[4] - at[3], at[1] - at[0] + 0.05f, "less often the longer it goes on");
            Stands("b");
        }

        [UnityTest]
        public IEnumerator ATokenThatIsRefusedIsNotTriedOverAndOver()
        {
            Places();
            _client.RetryFirst = 0.05f;
            var seen = new List<RestoreState>();
            _client.RestoredChanged += seen.Add;
            yield return Load("b");
            Restores[0].Answer(401);
            yield return Until(() => !_saves.Loading, "the load");
            yield return Wait(0.4f);
            Assert.AreEqual(1, Restores.Count);
            Assert.AreEqual(RestoreState.Behind, _client.Restored);
            Assert.IsTrue(_client.Doubt, "worth asking what is wrong with the server");
            Assert.IsTrue(_client.RetryRestore());
            yield return Until(() => Restores.Count == 2, "the retry");
            Restores[1].Answer(204);
            yield return Until(() => _client.Restored == RestoreState.InStep, "the server to have it");
            Assert.IsFalse(_client.RetryRestore(), "nothing to retry");
            CollectionAssert.AreEqual(new[] { RestoreState.Telling, RestoreState.Behind, RestoreState.Telling, RestoreState.InStep }, seen);
        }

        [UnityTest]
        public IEnumerator TheLastPlaceLoadedIsTheOneRememberedWhateverAnswersFirst([Values(false, true)] bool behind)
        {
            Places();
            yield return Load("b");
            if (behind) Restores[0].Answer(500);
            yield return Until(() => !_saves.Loading, "the first load");
            yield return Load("c");
            Restores[0].Answer(204);        // late, and about a place that was left
            yield return Until(() => !_saves.Loading, "the second load");
            yield return Wait(0.2f);
            Assert.AreEqual(RestoreState.Telling, _client.Restored);
            Assert.AreNotEqual(Session(Restores[0]), _client.SessionId);
            StringAssert.Contains("tower_c", Restores[1].Body);
            StringAssert.DoesNotContain("tower_b", Restores[1].Body);
            Restores[1].Answer(204);
            yield return Until(() => _client.Restored == RestoreState.InStep, "the server to have it");
            Assert.AreEqual(Session(Restores[1]), _client.SessionId);
            Assert.AreEqual(2, Restores.Count);
            Stands("c");
        }

        [UnityTest]
        public IEnumerator StartingOverLeavesNothingToTell([Values(false, true)] bool behind)
        {
            Places();
            _client.RetryFirst = 0.2f;
            yield return Load("b");
            yield return Until(() => !_saves.Loading, "the load");
            if (behind)
            {
                Restores[0].Answer(500);
                yield return Until(() => _client.Restored == RestoreState.Behind, "the failure");
            }
            _conductor.Abort();
            _client.NewSession();
            _world.ResetEverything(0f);
            string fresh = _client.SessionId;
            Restores[0].Answer(204);
            yield return Wait(0.6f);
            Assert.AreEqual(1, Restores.Count, "the place that was left is not told");
            Assert.AreEqual(RestoreState.InStep, _client.Restored);
            Assert.AreEqual(fresh, _client.SessionId, "nor taken up when its answer comes");
            _conductor.SubmitText("a beach");
            yield return Until(() => Turns.Count == 1, "the first turn of the new place");
            Assert.AreEqual(fresh, Session(Turns[0]));
        }

        [UnityTest]
        public IEnumerator TheTurnThatLoadsFinishesWhereItBeganAndTheNextIsAboutThePlaceLoaded()
        {
            Places();
            _conductor.SubmitText("bring back b");
            yield return Until(() => Turns.Count == 1, "the turn that loads");
            _conductor.SubmitText("paint the tower red");
            Turns[0].Answer(200, "{\"op\":\"saves\",\"act\":\"load\",\"name\":\"b\"}\n{\"op\":\"say\",\"text\":\"here it comes\"}\n" + Done);
            yield return Until(() => Restores.Count == 1, "the server to be told");
            Assert.AreNotEqual(Session(Turns[0]), Session(Restores[0]), "the turn in hand holds the old conversation, which may answer late");
            yield return Until(() => !_saves.Loading, "the load");
            yield return Wait(0.2f);
            Assert.AreEqual(1, Turns.Count, "the next one waits");
            Assert.IsTrue(Printed("here it comes"));
            Restores[0].Answer(204);
            yield return Until(() => Turns.Count == 2, "the next turn");
            Assert.AreEqual(Session(Restores[0]), Session(Turns[1]));
            yield return Until(() => _server.To("/v1/session/reset").Count == 1, "the old conversation to be forgotten");
            Assert.AreEqual(Session(Turns[0]), Session(_server.To("/v1/session/reset")[0]));
            Stands("b");
        }

        [Test]
        public void NoMoreIsToldThanTheServerTakes()
        {
            for (int i = 0; i < Ledger.MaxEntries + 150; i++)
            {
                Assert.IsTrue(Statement.TryParse("{\"op\":\"var\",\"name\":\"v" + i + "\",\"value\":" + i + "}", out Statement s));
                _saves.Record(s);
            }
            Play("{\"op\":\"spawn\",\"asset\":\"rock\",\"at\":[0,0,8]}");
            Assert.AreEqual(Ledger.MaxEntries + 151, _saves.Ledger.Count, "nothing is forgotten here");
            string all = _saves.ForServer();
            Assert.AreEqual(Ledger.MaxEntries, all.TrimEnd('\n').Split('\n').Length);
            Assert.LessOrEqual(Encoding.UTF8.GetByteCount(all), Saves.MaxBytes);
            StringAssert.DoesNotContain("\"_id\"", all);
        }
    }
}
