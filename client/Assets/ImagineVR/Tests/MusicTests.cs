using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Scores asked for faster than they can be made: one is made at a time, and only the last of them is heard.</summary>
    public sealed class MusicTests
    {
        GameObject _root, _head;
        World _world;
        Music _music;
        ManualResetEventSlim _gate;
        readonly List<string> _begun = new List<string>();
        int _now, _most;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = 1f / 72f;
            _head = new GameObject("TestHead");
            _head.AddComponent<AudioListener>();
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _world.Music = _music = new Music(_world);
            _gate = new ManualResetEventSlim(true);
            _begun.Clear();
            _now = _most = 0;
            _music.Making = mood =>
            {
                int now = Interlocked.Increment(ref _now);
                lock (_begun) { _begun.Add(mood); _most = Math.Max(_most, now); }
                try { _gate.Wait(20000); if (mood == "broken") throw new InvalidOperationException("no such mood"); }
                finally { Interlocked.Decrement(ref _now); }
            };
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _gate.Set();
            if (_root != null) Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string json)
        {
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            _world.Apply(s);
        }

        void Ask(string mood, string more = "") => Play("{\"op\":\"music\",\"mood\":\"" + mood + "\"" + more + "}");

        /// <summary>Until it is so, and no longer than a score can take on a slow machine.</summary>
        static IEnumerator Until(Func<bool> so, string what)
        {
            float end = Time.realtimeSinceStartup + 30f;
            while (!so()) { Assert.Less(Time.realtimeSinceStartup, end, what); yield return null; }
        }

        List<string> Begun() { lock (_begun) return _begun.ToList(); }

        AudioSource[] Sources() => _root.GetComponentsInChildren<AudioSource>().Where(s => s.name.StartsWith("Music")).ToArray();

        static int Clips() => Resources.FindObjectsOfTypeAll<AudioClip>().Count(c => c.name.StartsWith("Music_"));

        [UnityTest]
        public IEnumerator ABurstMakesOneAtATimeAndPlaysTheLast()
        {
            _gate.Reset();
            Ask("mood0");
            yield return Until(() => Begun().Count == 1, "the first is begun");
            for (int i = 1; i < 20; i++)
            {
                Ask("mood" + i);
                Assert.LessOrEqual(_music.Busy, 1);
                Assert.LessOrEqual(_music.Waiting, 1);
                if (i % 4 == 0) yield return null;
            }
            Assert.IsNull(_music.Playing);
            for (int i = 0; i < 60; i++) { Thread.Sleep(10); yield return null; }      // time for others to begin, if they would
            int together = Begun().Count;
            _gate.Set();
            var heard = new HashSet<string>();
            yield return Until(() => { if (_music.Playing != null) heard.Add(_music.Playing); return _music.Playing == "mood19"; }, "the last is played");
            for (int i = 0; i < 30; i++) { yield return null; heard.Add(_music.Playing); }
            Debug.Log("Runtime: of twenty scores asked for at once " + together + " were being made together and " + Begun().Count + " in all, " +
                Sources().Single(s => s.clip != null).clip.samples * 4 / 1024 + " KB of samples each");
            CollectionAssert.AreEqual(new[] { "mood0", "mood19" }, Begun(), "none of those between was even begun");
            CollectionAssert.AreEqual(new[] { "mood19" }, heard, "the first came too late to be heard");
            Assert.AreEqual(1, _most, "at once");
            Assert.AreEqual(0, _music.Busy + _music.Waiting);
            Assert.AreEqual(1, Clips());
        }

        [UnityTest]
        public IEnumerator OneThatIsNoLongerWantedIsGivenUpPartWay()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Ask("calm", ",\"tempo\":40,\"energy\":1,\"instruments\":[\"pad\",\"bass\",\"arp\",\"drums\",\"bells\",\"lead\"]");
            yield return Until(() => _music.Playing == "calm", "played");
            double whole = watch.Elapsed.TotalMilliseconds;
            AudioClip clip = Sources().Single(s => s.clip != null).clip;
            Debug.Log("Runtime: the longest score: " + whole.ToString("0") + " ms, " + clip.samples * 4 / 1024 + " KB of samples");

            Ask("sad", ",\"tempo\":40,\"energy\":1,\"instruments\":[\"pad\",\"bass\",\"arp\",\"drums\",\"bells\",\"lead\"]");
            yield return Until(() => Begun().Count == 2, "begun");
            watch.Restart();
            yield return Until(() => watch.Elapsed.TotalMilliseconds > whole * 0.25, "well under way");
            Assert.AreEqual(1, _music.Busy, "precondition");
            watch.Restart();
            Play("{\"op\":\"music\",\"stop\":true}");
            yield return Until(() => _music.Busy == 0, "given up");
            Debug.Log("Runtime: one that is stopped is given up after " + watch.Elapsed.TotalMilliseconds.ToString("0") + " ms");
            Assert.Less(watch.Elapsed.TotalMilliseconds, Math.Max(whole * 0.25, 50.0));
        }

        [UnityTest]
        public IEnumerator NothingIsPlayedAfterAStopOrAClear()
        {
            foreach (string end in new[] { "{\"op\":\"music\",\"stop\":true}", "{\"op\":\"music\",\"mood\":\"none\"}", "{\"op\":\"clear\"}", "{\"op\":\"clear\",\"everything\":true}" })
            {
                lock (_begun) _begun.Clear();
                _gate.Reset();
                Ask("tense");
                yield return Until(() => Begun().Count == 1, "begun");
                Ask("epic");
                Play(end);
                Assert.AreEqual(0, _music.Waiting, end);
                _gate.Set();
                yield return Until(() => _music.Busy == 0, "done");
                for (int i = 0; i < 30; i++) { Assert.IsNull(_music.Playing, end); yield return null; }
                CollectionAssert.AreEqual(new[] { "tense" }, Begun(), end);
            }
            // and one that is asked for right after is not held against it
            _gate.Reset();
            Ask("tense");
            Play("{\"op\":\"clear\"}");
            Ask("calm");
            _gate.Set();
            yield return Until(() => _music.Playing == "calm", "the new place has its own");
        }

        [UnityTest]
        public IEnumerator AWorldThatIsGoneTakesItsScoresWithIt()
        {
            Ask("calm");
            yield return Until(() => _music.Playing == "calm", "played");
            _gate.Reset();
            Ask("tense");
            Ask("epic");
            yield return Until(() => Begun().Count == 2, "begun");
            Object.DestroyImmediate(_root);
            Assert.AreEqual(0, _music.Busy + _music.Waiting);
            _gate.Set();
            for (int i = 0; i < 60; i++) yield return null;
            CollectionAssert.AreEqual(new[] { "calm", "tense" }, Begun(), "what waited was never begun");
            Assert.AreEqual(0, Clips(), "and what was made has been given back");
        }

        [UnityTest]
        public IEnumerator AfterOneThatFailsTheNextIsPlayedAndFades()
        {
            Ask("broken");
            yield return Until(() => _music.Busy == 0, "it failed");
            Assert.IsNull(_music.Playing);

            Ask("calm", ",\"volume\":0.6");
            yield return Until(() => _music.Playing == "calm", "the next one is played");
            AudioSource calm = Sources().Single(s => s.clip != null);
            Assert.IsTrue(calm.isPlaying && calm.loop);
            Assert.Less(calm.volume, 0.1f, "it comes up slowly");
            for (int i = 0; i < 72 * 3; i++) yield return null;
            Assert.AreEqual(0.6f, calm.volume, 1e-3f);

            // a quieter one: what is playing goes down from where it is, never up, and is given back
            Ask("eerie", ",\"volume\":0.2");
            Assert.AreEqual(0.6f, calm.volume, 1e-3f, "as loud as it was while the next is made");
            yield return Until(() => _music.Playing == "eerie", "changed");
            AudioSource eerie = Sources().Single(s => s != calm);
            float last = 0.6f;
            for (int i = 0; i < 72 * 3; i++)
            {
                Assert.LessOrEqual(calm.volume, last + 1e-4f);
                if (calm.clip != null) Assert.Less(last - calm.volume, 0.02f, "without a step");
                last = calm.volume;
                yield return null;
            }
            Assert.IsNull(calm.clip);
            Assert.AreEqual(0.2f, eerie.volume, 1e-3f);
            Assert.AreEqual(1, Clips(), "one that is over is given back");

            Play("{\"op\":\"music\",\"stop\":true}");
            Assert.IsNull(_music.Playing);
            for (int i = 0; i < 72 * 3; i++) yield return null;
            Assert.IsFalse(Sources().Any(s => s.isPlaying));
            Assert.AreEqual(0, Clips());
        }
    }
}
