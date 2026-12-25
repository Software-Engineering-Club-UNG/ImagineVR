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
    /// Stopping a turn (#83): it ends at once wherever it is, what was built of it stays and is all there
    /// is, for the user, the story and the server, and nothing of it that comes later counts.
    /// </summary>
    public sealed class StopTests
    {
        const string Done = "{\"op\":\"done\",\"outcome\":\"world_changed\"}\n";

        GameObject _head, _root, _app;
        World _world;
        Terminal _terminal;
        TurnClient _client;
        Conductor _conductor;
        Saves _saves;
        FakeServer _server;
        string _folder;
        readonly List<bool> _ended = new List<bool>();

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = 1f / 72f;
            _folder = Path.Combine(Application.temporaryCachePath, "stop-test-" + Guid.NewGuid().ToString("N"));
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
            _client.RetryFirst = 60f;
            _conductor = _app.AddComponent<Conductor>();
            _conductor.World = _world;
            _conductor.Terminal = _terminal;
            _conductor.Client = _client;
            _saves = _app.AddComponent<Saves>();
            _saves.Init(_world, _client, _folder);
            _conductor.Saves = _saves;
            _client.Outcomes = _world.Outcomes.Header;
            _ended.Clear();
            _conductor.TurnEnded += _ended.Add;
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Pictures.Server = null;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_app);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsSortMode.None)) if (t != null && t.name == "Speech") Object.DestroyImmediate(t.gameObject);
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

        static IEnumerator Wait(float seconds) { for (float end = Time.realtimeSinceStartup + seconds; Time.realtimeSinceStartup < end;) yield return null; }

        static string Spawn(string id, float x = 0f) => "{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"rock\",\"at\":[" + x + ",0,8]}\n";
        bool There(string id) => _world.Objects.Get(id) != null;

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
            _saves.Record(s);
        }

        bool Printed(string text)
        {
            var all = new StringBuilder();
            foreach (var row in _terminal.GetComponentsInChildren<TMPro.TextMeshPro>(true)) if (row.name.StartsWith("Row")) all.Insert(0, row.text + " ");
            return Regex.Replace(Regex.Replace(all.ToString(), "<[^>]*>", ""), "\\s+", " ").Contains(text);
        }

        /// <summary>The last of a turn is asked, sent and played.</summary>
        IEnumerator Asked(string text, string reply)
        {
            int before = Turns.Count;
            _conductor.SubmitText(text);
            yield return Until(() => Turns.Count == before + 1, "\"" + text + "\" to be sent");
            Turns[before].Answer(200, reply + Done);
            yield return Until(() => !_conductor.Busy, "\"" + text + "\" to be played");
        }

        [UnityTest]
        public IEnumerator ItEndsWhereverItIsAndWhatIsThereIsWhatTheNextOneIsAbout(
            [Values("recording sent", "planning", "streaming", "queued", "detailing")] string stage)
        {
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play(Spawn("street"));
            if (stage == "recording sent") _conductor.SubmitAudio(new byte[64]); else _conductor.SubmitText("a large city");
            yield return Until(() => Turns.Count == 1, "the turn to be sent");
            FakeServer.Request turn = Turns[0];
            const string begun = "{\"op\":\"status\",\"state\":\"thinking\"}\n{\"op\":\"think\",\"text\":\"a grid of streets\"}\n";
            var built = new List<string>();
            switch (stage)
            {
                case "planning": turn.Send(begun); yield return Wait(0.2f); break;
                case "streaming":
                    turn.Send(begun + Spawn("first", 3f) + Spawn("second", 6f));
                    yield return Until(() => There("second"), "what was sent to be built");
                    built.AddRange(new[] { "first", "second" });
                    break;
                case "queued":
                    _conductor.Pace = 100f;
                    turn.Answer(200, begun + Spawn("first", 3f) + Spawn("ghost", 6f) + Done);
                    yield return Until(() => There("first"), "the first to be built");
                    yield return Wait(0.2f);
                    built.Add("first");
                    break;
                case "detailing":
                    turn.Send(begun + "{\"op\":\"make\",\"name\":\"kiosk\",\"parts\":[{\"shape\":\"cube\"}]}\n{\"op\":\"spawn\",\"id\":\"first\",\"asset\":\"kiosk\",\"at\":[3,0,8]}\n");
                    yield return Until(() => There("first"), "the rough one to stand");
                    built.Add("first");
                    break;
            }
            int vertices = stage == "detailing" ? Library.FindAsset("kiosk").Mesh.vertexCount : 0;
            string session = _client.SessionId;
            _conductor.SubmitText("and a harbour");
            _conductor.SubmitEvent("the bell rang");
            yield return null;
            Assert.IsTrue(_conductor.Busy);

            Assert.IsTrue(_conductor.Stop());
            // at once, in this very frame, whatever the server is doing
            Assert.IsFalse(_conductor.Busy);
            Assert.AreEqual(TerminalState.Ready, _terminal.State);
            Assert.IsNull(_terminal.Waiting);
            CollectionAssert.AreEqual(new[] { built.Count > 0 }, _ended);
            Assert.IsFalse(_conductor.Stop(), "there is nothing left to stop");
            _conductor.Pace = 0f;

            if (stage != "queued") yield return Until(() => turn.HungUp, "the server to be let go of");
            turn.Send(Spawn("ghost"));
            turn.Answer(200, "{\"op\":\"make\",\"name\":\"kiosk\",\"parts\":[{\"shape\":\"cube\"},{\"shape\":\"sphere\"}]}\n" + Spawn("ghost") + Done);
            yield return Until(() => Restores.Count == 1, "the server to be told what there is");
            yield return Wait(0.2f);
            Assert.IsFalse(There("ghost"), "late");
            Assert.IsTrue(There("street"));
            foreach (string id in built) Assert.IsTrue(There(id), id);
            if (stage == "detailing") Assert.AreEqual(vertices, Library.FindAsset("kiosk").Mesh.vertexCount, "late");
            Assert.AreEqual(1, Turns.Count, "what waited went with it");
            yield return Until(() => Printed(built.Count > 0 ? "stopped: what is built stays" : "stopped: nothing was changed"), "the user to be told");
            Assert.IsTrue(Printed("What you asked for after it is dropped too"));
            if (stage == "recording sent") Assert.IsTrue(Printed("(stopped)"));

            StringAssert.Contains("\"street\"", Restores[0].Body);
            StringAssert.DoesNotContain("ghost", Restores[0].Body);
            foreach (string id in built) StringAssert.Contains("\"" + id + "\"", Restores[0].Body);
            Assert.AreEqual(session, Restores[0].Header("X-Continues-Session"), "what was said before still holds");
            StringAssert.IsMatch("^\\{\"turn\":2,\"played\":\\[" + (built.Count > 0 ? "1,[1-9]" : "0,0") + "\\],\"of\":\\[\\]\\}$", Restores[0].Header("X-Outcomes"), "how far it had got");

            // an edit of what is there waits for the server to know what that is; and so does the story
            _conductor.SubmitText("paint the street red");
            _conductor.SubmitEvent("the bell rang again");
            yield return Wait(0.2f);
            Assert.AreEqual(1, Turns.Count);
            Restores[0].Answer(204);
            yield return Until(() => Turns.Count == 2, "the next request");
            Assert.AreEqual(Session(Restores[0]), Session(Turns[1]));
            // it says how far it got into the reply it stopped, and speaks of nothing in it: what never came is not missing
            StringAssert.IsMatch("^\\{\"turn\":2,\"played\":\\[" + (built.Count > 0 ? "1,[1-9]" : "0,0") + "\\],\"of\":\\[\\]\\}$", Turns[1].Header("X-Outcomes"));
            Turns[1].Answer(200, "{\"op\":\"modify\",\"id\":\"street\",\"tint\":\"#FF0000\"}\n" + Done);
            yield return Until(() => Turns.Count == 3, "the story");
            StringAssert.Contains("the bell rang again", Turns[2].Body);
            Turns[2].Answer(200, Spawn("bell", -3f) + Done);
            yield return Until(() => !_conductor.Busy, "the story to be played");
            Assert.Less(_world.Objects.Get("street").Tint.g, 0.1f, "still there to be changed");
            Assert.IsTrue(There("bell"));
            Assert.IsFalse(There("ghost"));
        }

        [UnityTest]
        public IEnumerator WithNoServerThereItStopsAllTheSameAndIsToldLater()
        {
            Play(Spawn("street"));
            _conductor.SubmitText("a large city");
            yield return Until(() => Turns.Count == 1, "the turn");
            Turns[0].Send(Spawn("first", 3f));
            yield return Until(() => There("first"), "the first");
            _client.Settings.ServerUrl = "http://127.0.0.1:1";      // nobody there
            Assert.IsTrue(_conductor.Stop());
            Assert.IsFalse(_conductor.Busy);
            yield return Until(() => _client.Restored == RestoreState.Behind, "the telling to fail");
            Assert.IsTrue(There("first") && There("street"));

            _client.Settings.ServerUrl = _server.Url;
            _conductor.SubmitText("paint the street red");
            yield return Until(() => Restores.Count == 1, "it to be told before it is asked");
            StringAssert.Contains("\"first\"", Restores[0].Body);
            Assert.IsNotNull(Restores[0].Header("X-Continues-Session"));
            Assert.AreEqual(1, Turns.Count);
            Restores[0].Answer(204);
            yield return Until(() => Turns.Count == 2, "the request");
        }

        [UnityTest]
        public IEnumerator WhatTheServerHasNotHeardOfOrHasAllBeenPlayedNeedsNoTelling()
        {
            _conductor.Pace = 100f;
            Turn script = _conductor.SubmitScript(Spawn("first") + Spawn("ghost", 3f));
            yield return Until(() => There("first"), "the first");
            Assert.IsTrue(_conductor.Stop());
            script.Push(Statement.Make("spawn", "id", "late", "asset", "rock"));
            _conductor.Pace = 0f;
            yield return Wait(0.2f);
            Assert.IsFalse(There("ghost") || There("late"));
            Assert.AreEqual(0, Restores.Count);
            Assert.AreEqual(RestoreState.InStep, _client.Restored);
        }

        [UnityTest]
        public IEnumerator StoppedAfterAClearThePlaceIsEmptyAndTheNextIsBuiltInIt()
        {
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"t\":0.2}");
            yield return Until(() => !_world.Terrain.Generating, "the ground");
            Play(Spawn("street"));
            _conductor.SubmitText("something else");
            yield return Until(() => Turns.Count == 1, "the turn");
            Turns[0].Send("{\"op\":\"clear\"}\n");
            yield return Until(() => !There("street") || _world.Objects.Get("street").Removing, "the clearing");
            Assert.IsTrue(_conductor.Stop());
            Assert.AreEqual(0, _saves.Ledger.Count, "neither the sky nor the ground is left waiting for what will not come");
            yield return Until(() => Restores.Count == 1, "the telling");
            Assert.AreEqual("", Restores[0].Body);
            Restores[0].Answer(204);
            yield return Until(() => _world.IsDark && !_world.Terrain.HasGround, "the dark room");
            yield return Asked("a rock", Spawn("only"));
            Assert.IsTrue(There("only"));
        }

        /// <summary>Four seconds of a hum, in a WAV file with no byte over 127, which is what the fake server can send.</summary>
        static string Hum()
        {
            var wav = new StringBuilder();
            void Number(int value, int bytes) { for (int i = 0; i < bytes; i++) wav.Append((char)(value >> 8 * i & 0xFF)); }
            const int size = 0x7F00;
            wav.Append("RIFF"); Number(36 + size, 4); wav.Append("WAVEfmt "); Number(16, 4); Number(1, 2); Number(1, 2);
            Number(8000, 4); Number(8000, 4); Number(1, 2); Number(8, 2); wav.Append("data"); Number(size, 4);
            for (int i = 0; i < size; i++) wav.Append((char)(i % 40 < 20 ? 100 : 127));
            return wav.ToString();
        }

        static int Speeches()
        {
            int n = 0;
            foreach (AudioSource source in Object.FindObjectsByType<AudioSource>(FindObjectsSortMode.None)) if (source.name == "Speech") n++;
            return n;
        }

        [UnityTest]
        public IEnumerator EveryVoiceIsCutShortAndOneOnItsWayIsNotHeard()
        {
            _conductor.SubmitText("tell me about it");
            yield return Until(() => Turns.Count == 1, "the turn");
            _conductor.Lines.SpeakAs(null, _server.Url + "/bark.wav");
            yield return Until(() => _server.To("/bark.wav").Count == 1, "the voice to be asked for");
            _server.To("/bark.wav")[0].Answer(200, Hum());
            yield return Until(() => Speeches() == 1, "the voice");
            _conductor.Lines.SpeakAs(null, _server.Url + "/late.wav");
            Turns[0].Send("{\"op\":\"say\",\"text\":\"Once\",\"audio\":\"" + _server.Url + "/say.wav\"}\n");
            yield return Until(() => _server.To("/late.wav").Count == 1 && _server.To("/say.wav").Count == 1, "two more");
            int hushed = _conductor.Lines.Hushed;

            Assert.IsTrue(_conductor.Stop());
            Assert.Greater(_conductor.Lines.Hushed, hushed);
            yield return null;
            Assert.AreEqual(0, Speeches());
            _server.To("/late.wav")[0].Answer(200, Hum());
            _server.To("/say.wav")[0].Answer(200, Hum());
            yield return Wait(0.3f);
            Assert.AreEqual(0, Speeches());
            Assert.IsNull(_conductor.transform.Find("Voiceover").GetComponent<AudioSource>().clip);

            // and what is said from now on is heard again
            _conductor.Lines.SpeakAs(null, _server.Url + "/next.wav");
            yield return Until(() => _server.To("/next.wav").Count == 1, "the next voice");
            _server.To("/next.wav")[0].Answer(200, Hum());
            yield return Until(() => Speeches() == 1, "the next voice to be heard");
        }

        [UnityTest]
        public IEnumerator APictureStillBeingMadeIsNotWaitedForAndOneFromBeforeIs()
        {
            if (!Pictures.Supported) Assert.Ignore("no pictures here");
            string Sign(string id, float x) => "{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"cube\",\"at\":[" + x + ",0,8],\"image_url\":\"" + _server.Url + "/v1/gen/" + id + "\"}\n";
            _server.Auto = r => { if (r.Path == "/v1/session/reset") r.Answer(204); else if (r.Path.StartsWith("/v1/gen/")) r.Answer(202); };
            Pictures.Server = _client.Settings;
            yield return Asked("a sign", Sign("before", -3f));
            yield return Wait(0.05f);
            for (int i = 0; i < 5; i++) yield return null;
            _conductor.SubmitText("another, and a painted sky");
            yield return Until(() => Turns.Count == 2, "the turn");
            Turns[1].Send(Sign("during", 3f) + "{\"op\":\"sky\",\"preset\":\"dusk\",\"image_url\":\"" + _server.Url + "/v1/gen/skies\"}\n");
            yield return Until(() => _world.Pictures.Sky != null, "the sky");
            Assert.AreEqual(2, _world.Pictures.OnShapes.Count);
            Pictures.Entry sky = _world.Pictures.Sky, during = null;
            foreach (Pictures.Entry e in _world.Pictures.OnShapes) if (e.Key == "during") during = e;

            Assert.IsTrue(_conductor.Stop());
            Assert.IsNull(_world.Pictures.Sky);
            Assert.AreEqual(1, _world.Pictures.OnShapes.Count);
            Assert.AreEqual("before", _world.Pictures.OnShapes[0].Key);
            var picture = new Texture2D(4, 4);
            _world.Pictures.Arrive(during, picture);
            _world.Pictures.Arrive(sky, new Texture2D(4, 4));
            Assert.IsNull(during.Texture, "late");
            Assert.IsNull(_world.Pictures.Sky, "late");
            Assert.IsTrue(There("during"), "the plain shape stays");
            string kept = string.Join("\n", _saves.Ledger.Lines());
            StringAssert.Contains("/v1/gen/before", kept);
            StringAssert.DoesNotContain("/v1/gen/during", kept, "or it would turn up when this place is loaded");
            StringAssert.DoesNotContain("/v1/gen/skies", kept);
            StringAssert.Contains("\"dusk\"", kept);
        }

        [UnityTest]
        public IEnumerator StoppingATurnThatLoadsDoesNotLeaveHalfAPlace()
        {
            Play(Spawn("old"));
            Play(Spawn("more", 3f));
            Assert.IsTrue(_saves.Save("home"));
            _saves.Flush();
            _world.ResetEverything(0f);
            Play(Spawn("here"));
            _conductor.SubmitText("take me home");
            yield return Until(() => Turns.Count == 1, "the turn");
            Turns[0].Send("{\"op\":\"saves\",\"act\":\"load\",\"name\":\"home\"}\n");
            yield return Until(() => _saves.Loading, "the load");
            Assert.IsTrue(_conductor.Stop());
            yield return Until(() => !_saves.Loading, "the place");
            Assert.IsTrue(There("old") && There("more"));
            Assert.IsFalse(There("here"));
            FakeServer.Request last = Restores[Restores.Count - 1];
            StringAssert.Contains("\"more\"", last.Body);
            StringAssert.DoesNotContain("\"here\"", last.Body);
            Assert.IsNull(last.Header("X-Continues-Session"), "what was said was said elsewhere");
        }
    }
}
