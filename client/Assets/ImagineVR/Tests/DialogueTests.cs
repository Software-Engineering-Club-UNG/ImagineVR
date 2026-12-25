using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The lines of a story are heard in the order they were said, whatever order their voices come in (#184).</summary>
    public sealed class DialogueTests : InApp
    {
        // told apart by how long they are, in samples at 8000 a second
        const int First = 2867, Second = 3607, Third = 2411, Fourth = 3075;

        sealed class Heard
        {
            public int Samples;
            public Vector3 At;
            public float From, To;
            public AudioSource Source;
        }

        readonly List<Heard> _heard = new List<Heard>();

        [SetUp]
        public void Listen()
        {
            _heard.Clear();
            _server.Auto = r => { if (r.Path != "/v1/turn" && r.Path != "/v1/speak" && !r.Path.EndsWith(".wav")) r.Answer(204); };
            _app.StartCoroutine(Listening());
        }

        [TearDown]
        public void Silence()
        {
            foreach (AudioSource source in Object.FindObjectsByType<AudioSource>(FindObjectsSortMode.None)) if (source.name == "Speech") Object.DestroyImmediate(source.gameObject);
        }

        /// <summary>Notes every voice as it is heard: from when to when, and where.</summary>
        IEnumerator Listening()
        {
            while (true)
            {
                foreach (AudioSource source in Object.FindObjectsByType<AudioSource>(FindObjectsSortMode.None))
                {
                    if (source.name != "Speech" || !source.isPlaying) continue;
                    Heard heard = _heard.Find(h => h.Source == source);
                    if (heard == null) _heard.Add(heard = new Heard { Source = source, Samples = source.clip.samples, From = Time.realtimeSinceStartup, At = source.transform.position });
                    heard.To = Time.realtimeSinceStartup;
                }
                yield return null;
            }
        }

        /// <summary>A hum of so many samples, in a WAV file with no byte over 127, which is what the fake server can send.</summary>
        static string Hum(int samples)
        {
            var wav = new StringBuilder();
            void Number(int value, int bytes) { for (int i = 0; i < bytes; i++) wav.Append((char)(value >> 8 * i & 0xFF)); }
            wav.Append("RIFF"); Number(0x0F00, 4); wav.Append("WAVEfmt "); Number(16, 4); Number(1, 2); Number(1, 2);
            Number(8000, 4); Number(8000, 4); Number(1, 2); Number(8, 2); wav.Append("data"); Number(samples, 4);
            for (int i = 0; i < samples; i++) wav.Append((char)(i % 40 < 20 ? 100 : 127));
            return wav.ToString();
        }

        void AssertHeard(params int[] samples) => CollectionAssert.AreEqual(samples, _heard.Select(h => h.Samples));
        /// <summary>How many voices are kept in memory: those of this test are known by their length.</summary>
        static int Kept() => Resources.FindObjectsOfTypeAll<AudioClip>().Count(c => new[] { First, Second, Third, Fourth }.Contains(c.samples) && c.frequency == 8000);

        IEnumerator Someone(string id, float x)
        {
            Play("{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"knight\",\"name\":\"" + id + "\",\"behavior\":\"still\",\"at\":[" + x + ",0,5]}");
            yield return Frames(3);
        }

        static Vector3 Mouth(string id) => Creature.All.Single(c => c.GroupId == id).transform.position + Vector3.up * 1.5f;

        /// <summary>A line of the script, whose voice the server has named already.</summary>
        void Says(string who, string text, string clip) =>
            Play("{\"op\":\"" + (who != null ? "speak\",\"id\":\"" + who : "narrate") + "\",\"text\":\"" + text + "\",\"audio\":\"" + _server.Url + "/" + clip + ".wav\"}");

        IEnumerator Comes(string clip, int samples)
        {
            yield return Until(() => _server.To("/" + clip + ".wav").Count == 1, clip + " to be asked for");
            _server.To("/" + clip + ".wav")[0].Answer(200, Hum(samples));
            yield return Frames(20);
        }

        IEnumerator Wait(float seconds) { for (float end = Time.realtimeSinceStartup + seconds; Time.realtimeSinceStartup < end;) yield return null; }

        [UnityTest]
        public IEnumerator LinesAreHeardInTheOrderTheyWereSaidEachFromItsSpeaker()
        {
            yield return Someone("guide", -2f);
            yield return Someone("ann", 2f);
            Says("guide", "What has roots that nobody sees?", "one");
            // the second is a rule's, which has to ask for its voice first
            ImagineApp.Quiet = false;
            Play("{\"op\":\"when\",\"id\":\"answer\",\"event\":\"start\",\"do\":[{\"act\":\"speak\",\"id\":\"ann\",\"text\":\"A mountain!\"}]}");
            yield return Until(() => _server.To("/v1/speak").Count == 1, "the rule's line");
            StringAssert.Contains("A mountain!", _server.To("/v1/speak")[0].Body);
            Says(null, "And so it was.", "three");

            yield return Comes("three", Third);
            _server.To("/v1/speak")[0].Answer(200, "{\"audio\":\"" + _server.Url + "/two.wav\"}");
            yield return Comes("two", Second);
            Assert.AreEqual(0, _heard.Count, "they wait for the riddle");
            Vector3 guide = Mouth("guide"), ann = Mouth("ann");
            yield return Comes("one", First);
            yield return Until(() => _heard.Count == 3 && !_heard[2].Source, "all three to be heard");
            yield return Frames(2);

            AssertHeard(First, Second, Third);
            for (int i = 1; i < 3; i++) Assert.Greater(_heard[i].From, _heard[i - 1].To, "one at a time");
            Assert.Less(Vector3.Distance(_heard[0].At, guide), 0.3f);
            Assert.Less(Vector3.Distance(_heard[1].At, ann), 0.3f);
            Assert.Less(Vector3.Distance(_heard[2].At, _app.Rig.Head.position), 1f, "the narrator is close by");
            Assert.AreEqual(0, Kept());
        }

        [UnityTest]
        public IEnumerator AVoiceThatDoesNotComeIsWaitedForOnlySoLong([Values(false, true)] bool refused)
        {
            _app.Conductor.Lines.VoiceWait = refused ? 60f : 0.8f;
            _app.Conductor.Lines.VoiceTurnWait = refused ? 60f : 0.2f;
            yield return Someone("guide", -2f);
            yield return Someone("ann", 2f);
            float said = Time.realtimeSinceStartup;
            Says("guide", "What has roots?", "one");
            Says("ann", "A mountain!", "two");
            yield return Comes("two", Second);
            if (refused) _server.To("/one.wav")[0].Answer(404);
            else Assert.AreEqual(0, _heard.Count, "it is given a while");
            yield return Until(() => _heard.Count == 1, "the second line");
            AssertHeard(Second);
            if (!refused) Assert.GreaterOrEqual(_heard[0].From - said, 0.75f);
            Assert.IsTrue(Object.FindObjectsByType<TextMeshPro>(FindObjectsSortMode.None).Any(t => t.text.Contains("What has roots?")), "what was not heard can be read");

            // what comes too late is not heard after what followed it
            if (!refused) _server.To("/one.wav")[0].Answer(200, Hum(First));
            yield return Until(() => !_heard[0].Source, "the second line to end");
            yield return Wait(0.3f);
            AssertHeard(Second);        // still
            Assert.AreEqual(0, Kept());
        }

        [UnityTest]
        public IEnumerator SomeoneWhoHasGoneIsHeardFromWhereTheyStood()
        {
            yield return Someone("guide", -2f);
            yield return Someone("ann", 2f);
            Vector3 stood = Mouth("ann");
            Says("guide", "What has roots?", "one");
            Says("ann", "Farewell.", "two");
            yield return Comes("two", Second);
            Play("{\"op\":\"remove\",\"id\":\"ann\"}");
            yield return Until(() => !Creature.All.Any(c => c != null && c.GroupId == "ann"), "ann to go");
            yield return Comes("one", First);
            yield return Until(() => _heard.Count == 2, "both");
            AssertHeard(First, Second);
            Assert.Less(Vector3.Distance(_heard[1].At, stood), 0.5f);
            Assert.AreEqual(1f, _heard[1].Source.spatialBlend);
        }

        [UnityTest]
        public IEnumerator NothingOfASceneThatIsOverIsHeard([Values("stopped", "replaced", "started over")] string how)
        {
            _app.Conductor.SubmitText("tell me a story");
            yield return Until(() => Turns.Count == 1, "the turn");
            yield return Someone("guide", -2f);
            Says("guide", "What has roots?", "one");
            Says(null, "Nobody knew.", "two");
            Says(null, "Or did they?", "three");
            yield return Comes("one", First);
            yield return Comes("two", Second);
            yield return Until(() => _heard.Count == 1, "the first line");
            Assert.AreEqual(2, Kept(), "one heard, one ready");

            if (how == "stopped") Assert.IsTrue(_app.Conductor.Stop());
            else if (how == "replaced")
            {
                Turns[0].Send("{\"op\":\"clear\"}\n");
                yield return Until(() => _app.World.Objects.Get("guide") == null || _app.World.Objects.Get("guide").Removing, "the clearing");
            }
            else _app.ResetEverything("test");
            yield return null;
            yield return null;
            Assert.IsFalse(_heard[0].Source, "cut short");
            Assert.AreEqual(0, Kept(), "what was ready is given back");
            _server.To("/three.wav")[0].Answer(200, Hum(Third));
            yield return Wait(0.8f);
            AssertHeard(First);

            // and what the next one says is
            Says(null, "Once more.", "four");
            yield return Comes("four", Fourth);
            yield return Until(() => _heard.Count == 2, "the next scene's line");
            AssertHeard(First, Fourth);
            yield return Until(() => !_heard[1].Source, "it to end");
            yield return Frames(2);
            Assert.AreEqual(0, Kept());
        }

        [UnityTest]
        public IEnumerator WhatIsCalledOutInPassingWaitsForNoStory()
        {
            yield return Frames(3);     // the app has started, quietly
            Says(null, "Long ago.", "one");
            ImagineApp.Quiet = false;
            Play("{\"op\":\"spawn\",\"id\":\"guard\",\"asset\":\"knight\",\"name\":\"Ned\",\"behavior\":\"still\",\"says\":[\"Halt!\"],\"at\":[0,0,6]}");
            yield return Frames(3);
            _app.World.Vehicle.PlaceAt(new Vector3(0f, 0f, 3f), 0f);     // the user walks up
            yield return Until(() => _server.To("/v1/speak").Count == 1, "the guard to call out");
            StringAssert.Contains("Halt!", _server.To("/v1/speak")[0].Body);
            _server.To("/v1/speak")[0].Answer(200, "{\"audio\":\"" + _server.Url + "/halt.wav\"}");
            yield return Comes("halt", Fourth);
            yield return Until(() => _heard.Count == 1, "it to be heard");
            AssertHeard(Fourth);
            yield return Comes("one", First);
            yield return Until(() => _heard.Count == 2, "the story, which is not lost by it");
        }

        [UnityTest]
        public IEnumerator ALineSaidOverAndOverDoesNotPileUp()
        {
            for (int i = 0; i < 40; i++) Says(null, "Ouch!", "same");
            for (int i = 0; i < 40; i++) Says(null, "Wave " + i, "wave");
            yield return Frames(20);
            Assert.AreEqual(1, _server.To("/same.wav").Count);
            Assert.LessOrEqual(_server.To("/wave.wav").Count, 12);
        }
    }
}
