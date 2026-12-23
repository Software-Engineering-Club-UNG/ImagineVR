using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The turns on their way to the server: a story calling back across a reset, and who the user was speaking to.</summary>
    public sealed class ConversationTests
    {
        const string Done = "{\"op\":\"done\",\"outcome\":\"talked\"}\n";

        GameObject _head, _root, _app;
        World _world;
        Terminal _terminal;
        TurnClient _client;
        Conductor _conductor;
        FakeServer _server;

        [SetUp]
        public void SetUp()
        {
            _server = new FakeServer();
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
            _conductor = _app.AddComponent<Conductor>();
            _conductor.World = _world;
            _conductor.Terminal = _terminal;
            _conductor.Client = _client;
        }

        [TearDown]
        public void TearDown()
        {
            Library.ForgetMade();
            Object.DestroyImmediate(_app);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            _server.Dispose();
        }

        List<FakeServer.Request> Turns => _server.To("/v1/turn");

        static IEnumerator Until(Func<bool> met, string what)
        {
            float end = Time.realtimeSinceStartup + 5f;
            while (!met())
            {
                Assert.Less(Time.realtimeSinceStartup, end, "waited too long for " + what);
                yield return null;
            }
        }

        static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        /// <summary>As starting over does it: what is in hand is dropped and the server is met afresh.</summary>
        void StartOver()
        {
            _conductor.Abort();
            _client.NewSession();
        }

        // ------------------------------------------------------------------ a story calling back (#57)

        [UnityTest]
        public IEnumerator AStoryEventDroppedWhileQueuedDoesNotSilenceTheNextPlace()
        {
            _conductor.SubmitText("a long build");
            yield return Until(() => Turns.Count == 1, "the long turn");
            _conductor.SubmitEvent("old place, queued");
            _conductor.SubmitEvent("and again");
            yield return Frames(5);
            Assert.AreEqual(1, Turns.Count, "the event waits its turn");

            StartOver();
            _conductor.SubmitEvent("new place");
            yield return Until(() => Turns.Count == 2, "the new place's event");
            StringAssert.Contains("new place", Turns[1].Body);
            yield return Frames(10);
            Assert.AreEqual(2, Turns.Count);
        }

        [UnityTest]
        public IEnumerator AStoryEventDroppedInFlightIsForgottenAndItsLateReplyIgnored()
        {
            _conductor.SubmitEvent("old place, in flight");
            yield return Until(() => Turns.Count == 1, "the event");
            _conductor.SubmitEvent("while it is out");
            yield return Frames(5);
            Assert.AreEqual(1, Turns.Count, "one at a time");

            StartOver();
            _conductor.SubmitEvent("new place");
            yield return Until(() => Turns.Count == 2, "the new place's event");
            // the old scene's answer turns up now: nothing of it is played, and it releases nothing
            Turns[0].Answer(200, "{\"op\":\"spawn\",\"id\":\"ghost\",\"asset\":\"knight\"}\n" + Done);
            yield return Frames(20);
            Assert.IsNull(_world.Objects.Get("ghost"));
            _conductor.SubmitEvent("still one at a time");
            yield return Frames(5);
            Assert.AreEqual(2, Turns.Count);

            Turns[1].Answer(200, Done);
            yield return Until(() => !_conductor.Busy, "the event to finish");
            _conductor.SubmitEvent("the next one");
            yield return Until(() => Turns.Count == 3, "an event after a finished one");
            StringAssert.Contains("the next one", Turns[2].Body);
        }

        // ------------------------------------------------------------------ who was spoken to (#56)

        string _gaze;
        int _score;

        /// <summary>
        /// Says something to whoever is looked at (null: the builder) while a long turn is ahead of it,
        /// looks elsewhere, lets the long turn finish, and hands back what was then sent, or null.
        /// </summary>
        IEnumerator SaidWhileBusy(string at, string then, bool aloud, Action meanwhile, Action<FakeServer.Request> sent)
        {
            int before = Turns.Count;
            _gaze = null;
            _conductor.SubmitText("a long build");
            yield return Until(() => Turns.Count == before + 1, "the long turn");
            _gaze = at;
            if (aloud) _conductor.SubmitAudio(new byte[64]);
            else _conductor.SubmitText("hello there");
            _gaze = then;
            _score++;
            yield return Frames(3);
            Assert.AreEqual(before + 1, Turns.Count, "it waits its turn");
            Assert.AreEqual((at ?? "builder").Replace('_', ' '), _terminal.Waiting, "and says who it waits for");
            meanwhile?.Invoke();
            Turns[before].Answer(200, Done);
            yield return Until(() => Turns.Count == before + 2 || !_conductor.Busy, "the waiting turn");
            Assert.IsNull(_terminal.Waiting);
            FakeServer.Request request = Turns.Count == before + 2 ? Turns[before + 1] : null;
            sent(request);
            request?.Answer(200, Done);
            yield return Until(() => !_conductor.Busy, "everything to finish");
        }

        void Someone(string id, float x) =>
            Apply("{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"knight\",\"name\":\"" + id + "\",\"at\":[" + x + ",0,4]}");

        void Apply(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        bool Printed(string text)
        {
            var all = new System.Text.StringBuilder();
            foreach (var row in _terminal.GetComponentsInChildren<TMPro.TextMeshPro>(true)) if (row.name.StartsWith("Row")) all.Insert(0, row.text + " ");
            return System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(all.ToString(), "<[^>]*>", ""), "\\s+", " ").Contains(text);
        }

        [UnityTest]
        public IEnumerator WordsGoToWhoeverWasSpokenToWhenTheyWereSaid()
        {
            _client.TalkTo = () => _gaze;
            _client.PlayState = () => "score " + _score;
            Someone("ann", -1f);
            Someone("bo", 1f);
            yield return Frames(5);

            foreach (bool aloud in new[] { false, true })
            {
                // one character, then another
                yield return SaidWhileBusy("ann", "bo", aloud, null, r => Assert.AreEqual("ann", r.Header("X-Talk-To")));
                Assert.AreEqual("score " + _score, Turns[Turns.Count - 1].Header("X-Play-State"), "the game is read as it goes out");
                // a character, then nobody
                yield return SaidWhileBusy("ann", null, aloud, null, r => Assert.AreEqual("ann", r.Header("X-Talk-To")));
                // the builder, then a character
                yield return SaidWhileBusy(null, "bo", aloud, null, r => Assert.IsNull(r.Header("X-Talk-To")));
            }
        }

        [UnityTest]
        public IEnumerator WordsForSomeoneWhoHasGoneAreNotToldToAnyoneElse()
        {
            _client.TalkTo = () => _gaze;
            Someone("old_ann", -1f);
            Someone("bo", 1f);
            yield return Frames(5);

            yield return SaidWhileBusy("old_ann", "bo", false, () => Apply("{\"op\":\"remove\",\"id\":\"old_ann\"}"), Assert.IsNull);
            yield return Until(() => Printed("old ann is no longer here, so that was not sent to anyone"), "the player to be told");
        }
    }
}
