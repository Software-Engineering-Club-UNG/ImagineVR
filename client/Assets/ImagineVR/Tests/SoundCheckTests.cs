using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Trying the microphone (#186): what is said of what it hears, with a microphone that hears what the test gives it.</summary>
    public sealed class SoundCheckTests
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        IEar _before;
        FakeEar _ear;
        GameObject _on;
        SoundCheck _check;
        float _volume;

        [SetUp]
        public void SetUp()
        {
            _before = Ear.Here;
            Ear.Here = _ear = new FakeEar();
            _volume = AudioListener.volume;
            AudioListener.volume = 0f;          // it is played, and nobody has to hear a test
            _on = new GameObject("Sound check", typeof(AudioListener));
            _check = new SoundCheck(_on);
        }

        [TearDown]
        public void TearDown()
        {
            _check.Close();
            Object.DestroyImmediate(_on);
            AudioListener.volume = _volume;
            Ear.Here = _before;
        }

        /// <summary>So many seconds of that, as they come in at 72 pictures a second.</summary>
        void Hears(float seconds, Func<float, float> sound)
        {
            for (float t = 0f; t < seconds - 0.001f; t += 1f / 72f)
            {
                float from = t;
                _ear.Hears(1f / 72f, s => sound(from + s));
                _check.Tick(1f / 72f);
            }
        }

        static float TooLoud(float t) => FakeEar.Speech(2.5f)(t);

        [Test]
        public void EachThingThatCanBeWrongIsSaidInItsOwnWords()
        {
            var said = new List<(string Big, string Small)>();
            void Says(SoundCheck.Step step, SoundCheck.Found found)
            {
                Assert.AreEqual((step, found), (_check.Now, _check.Finds));
                CollectionAssert.DoesNotContain(said.Select(each => each.Big), _check.Words(true).Big);
                CollectionAssert.DoesNotContain(said.Select(each => each.Small), _check.Words(true).Small);
                Assert.LessOrEqual(_check.Words(true).Big.Length, 29, "it is read at a glance, in one line");
                said.Add(_check.Words(true));
            }

            _ear.There = false;
            _check.Open(true);
            Says(SoundCheck.Step.Waits, SoundCheck.Found.NoMicrophone);
            _ear.There = true;
            _ear.Allowed = false;
            _check.Tick(1.1f);
            Says(SoundCheck.Step.Waits, SoundCheck.Found.NotAllowed);
            StringAssert.Contains("Settings", _check.Words(true).Small);
            Assert.AreEqual((0, 0), (_ear.Asked, _ear.Opened), "it was asked for nothing, as there was none");
            _check.Open(true);
            _check.Tick(1.1f);
            Assert.AreEqual((1, 0), (_ear.Asked, _ear.Opened), "once is enough");
            _ear.Allowed = true;
            _check.Tick(1.1f);
            Says(SoundCheck.Step.Listens, SoundCheck.Found.Nothing);

            Hears(3.5f, FakeEar.Nothing);
            Assert.AreEqual(SoundCheck.Found.Nothing, _check.Finds, "they may think for a moment");
            Hears(1f, FakeEar.Nothing);
            Says(SoundCheck.Step.Listens, SoundCheck.Found.Silence);
            Hears(1f, FakeEar.Speech());
            Assert.AreEqual((SoundCheck.Found.Nothing, "I can hear you"), (_check.Finds, _check.Words(true).Big), "it listens on by itself");
            Hears(2.2f, FakeEar.Speech());
            Says(SoundCheck.Step.Has, SoundCheck.Found.Good);

            _check.Open(false);
            Hears(3.2f, TooLoud);
            Says(SoundCheck.Step.Has, SoundCheck.Found.TooLoud);

            // a microphone that is there and gives nothing at all
            _check.Open(false);
            for (int i = 0; i < 5; i++) _check.Tick(1f);
            Assert.AreEqual(SoundCheck.Found.Silence, _check.Finds);
        }

        [Test]
        public void OneBangIsNotTooLoudAndAKnockIsNoSpeech()
        {
            _check.Open(false);
            Hears(3.2f, t => t > 1.2f && t < 1.32f ? 3f * Mathf.Sin(t * 900f) : FakeEar.Speech()(t));
            Assert.AreEqual((SoundCheck.Step.Has, SoundCheck.Found.Good), (_check.Now, _check.Finds));

            _check.Open(false);
            Hears(0.1f, t => 0.6f * Mathf.Sin(t * 900f));
            Hears(3.2f, FakeEar.Nothing);
            Assert.AreEqual(SoundCheck.Step.Listens, _check.Now, "nobody has said anything yet");
            Hears(3.2f, FakeEar.Speech());
            Assert.AreEqual(SoundCheck.Found.Good, _check.Finds);
        }

        [Test]
        public void TheLevelMovesWithTheVoice()
        {
            _check.Open(false);
            Hears(0.2f, FakeEar.Nothing);
            Assert.Less(_check.Level, 0.05f);
            Hears(0.3f, FakeEar.Speech(0.05f));
            float low = _check.Level;
            Hears(1f, FakeEar.Nothing);
            Assert.Less(_check.Level, 0.05f, "and sinks when they are silent");
            Hears(0.3f, FakeEar.Speech(0.12f));
            Assert.Greater(low, 0.1f);
            Assert.Greater(_check.Level, 1.5f * low);
        }

        /// <summary>Three seconds from the first word on, with a little before it, whatever the microphone records in; and as push-to-talk would send it.</summary>
        [Test]
        public void ItKeepsThreeSecondsOfWhatWasSaid([Values(16000, 48000)] int rate, [Values(1, 2)] int channels)
        {
            (_ear.Rate, _ear.Channels) = (rate, channels);
            Assert.IsNull(_check.Wav());
            _check.Open(false);
            Hears(7f, FakeEar.Nothing);         // it goes round in ten seconds
            Hears(4f, FakeEar.Speech());
            Assert.AreEqual(SoundCheck.Step.Has, _check.Now);
            Assert.IsFalse(_ear.IsOpen, "nobody listens any more");
            byte[] wav = _check.Wav();
            Assert.AreEqual(44 + 3 * 16000 * 2, wav.Length);
            float Loud(float from, float to)
            {
                float most = 0f;
                for (int i = (int)(from * 16000); i < (int)(to * 16000); i++) most = Mathf.Max(most, Mathf.Abs(BitConverter.ToInt16(wav, 44 + 2 * i) / 32767f));
                return most;
            }
            Assert.Less(Loud(0f, 0.09f), 0.01f, "the silence before it");
            Assert.AreEqual(0.25f, Loud(0.15f, 0.4f), 0.03f, "the first word");
            Assert.Less(Loud(0.56f, 0.64f), 0.01f, "the pause after it");
            Assert.AreEqual(0.25f, Loud(2.65f, 2.95f), 0.03f, "and the last");
        }

        [UnityTest]
        public IEnumerator ItIsPlayedWhenTheySaySoAndStopsWhenTheyLeave()
        {
            var speaker = _on.GetComponent<AudioSource>();
            _check.Play();
            Assert.IsFalse(speaker.isPlaying, "there is nothing yet");
            _check.Open(false);
            Hears(3.2f, FakeEar.Speech());
            yield return null;
            Assert.IsFalse(speaker.isPlaying, "not by itself");
            _check.Play();
            Assert.AreEqual((SoundCheck.Step.Plays, true), (_check.Now, speaker.isPlaying));
            AudioClip clip = speaker.clip;
            Assert.That(clip.length, Is.InRange(2.8f, 3.01f), "(they spoke at once, so there was no silence to keep from before it)");
            float most = 0f;
            for (int i = 0; i < 20; i++) { _check.Tick(Time.unscaledDeltaTime); most = Mathf.Max(most, _check.Level); yield return null; }
            Assert.Greater(most, 0.5f, "what is played can be seen as well");
            _check.Close();
            yield return null;
            Assert.IsFalse(speaker.isPlaying || clip != null || speaker.clip != null, "it is still heard");

            // to its end by itself, and once more
            _check.Open(false);
            Hears(3.2f, FakeEar.Speech());
            for (int again = 0; again < 2; again++)
            {
                _check.Play();
                float began = Time.realtimeSinceStartup;
                while (_check.Now == SoundCheck.Step.Plays && Time.realtimeSinceStartup - began < 6f) { _check.Tick(Time.unscaledDeltaTime); yield return null; }
                Assert.AreEqual(SoundCheck.Step.Has, _check.Now);
                Assert.That(Time.realtimeSinceStartup - began, Is.InRange(2.5f, 4.5f));
            }
        }

        [Test]
        public void ClosedNothingOfItIsLeft([Values(SoundCheck.Step.Waits, SoundCheck.Step.Listens, SoundCheck.Step.Has, SoundCheck.Step.Plays)] SoundCheck.Step at)
        {
            _ear.Allowed = at != SoundCheck.Step.Waits;
            _check.Open(false);
            Hears(at == SoundCheck.Step.Listens ? 1f : 3.2f, FakeEar.Speech());
            if (at == SoundCheck.Step.Plays) _check.Play();
            Assert.AreEqual(at, _check.Now);
            _check.Close();
            Assert.IsFalse(_ear.IsOpen);
            foreach (string each in new[] { "_sample", "_ring", "_piece" }) Assert.IsNull(typeof(SoundCheck).GetField(each, Hidden).GetValue(_check), each);
            Assert.AreEqual((SoundCheck.Step.Closed, 0f, false), (_check.Now, _check.Level, _check.Hears));
            Assert.IsNull(_check.Wav());
            _check.Tick(2f);
            Assert.AreEqual((SoundCheck.Step.Closed, false), (_check.Now, _ear.IsOpen));
        }
    }

    /// <summary>The same while playing alone: help with empty hands (VoiceTrial). Nobody hears of it, nothing is written, and talking is as before.</summary>
    public sealed class VoiceTrialTests : InApp
    {
        IEar _before;
        FakeEar _ear;
        float _volume;

        [SetUp] public void Listens() { (_before, _volume) = (Ear.Here, AudioListener.volume); Ear.Here = _ear = new FakeEar(); AudioListener.volume = 0f; }
        [TearDown] public void LetsGo() { (Ear.Here, AudioListener.volume) = (_before, _volume); }

        IEnumerator Hears(float seconds, Func<float, float> sound)
        {
            for (float t = 0f; t < seconds; t += 0.25f)
            {
                float from = t;
                _ear.Hears(0.25f, s => sound(from + s));
                yield return null;
            }
        }

        IEnumerator Press(Key key) { yield return Keys(key); yield return Keys(); }

        string Speaker() => _app.GetComponents<AudioSource>().Any(each => each.isPlaying && each.clip != null && each.clip.name == "Microphone test") ? "plays" : "is silent";

        List<string> Files() => Directory.GetFiles(ImagineApp.DataFolder, "*", SearchOption.AllDirectories).OrderBy(each => each)
            .Select(each => each + (each == SessionLog.Path ? "" : " " + File.ReadAllText(each).GetHashCode())).ToList();

        [UnityTest]
        public IEnumerator WhoPlaysAloneTriesItWithEmptyHandsAndTheNextTimeTheyTalkIsAWish()
        {
            yield return Frames(3);
            int asked = _server.All.Count;
            List<string> files = Files();
            long told = new FileInfo(SessionLog.Path).Length;
            yield return Press(Key.H);
            Assert.AreEqual((TerminalState.Listening, true, false), (_app.Terminal.State, _ear.IsOpen, _app.Voice.enabled));
            yield return Until(() => Printed().Contains("Say something."), "what to do");
            yield return Hears(1f, FakeEar.Speech(0.06f));
            QuestLobbyTests.Pictured(_app.Rig.Cam, "microphone-alone-1-hears");
            yield return Hears(3f, FakeEar.Speech());
            Assert.AreEqual((TerminalState.Ready, false, true), (_app.Terminal.State, _ear.IsOpen, _app.Voice.enabled));
            yield return Until(() => Printed().Contains("That was good.") && Printed().Contains("Press H to hear it."), "how it was");
            QuestLobbyTests.Pictured(_app.Rig.Cam, "microphone-alone-2-good");
            Assert.AreEqual("is silent", Speaker());
            yield return Press(Key.H);
            Assert.AreEqual("plays", Speaker());

            // talk ends it, and is no wish for as long as it is held
            yield return Keys(Key.Space);
            Assert.AreEqual(("is silent", false), (Speaker(), _ear.IsOpen));
            yield return Frames(20);
            Assert.IsFalse(_ear.IsOpen, "what was held as it ended would be a wish");
            yield return Keys();
            yield return Press(Key.H);
            yield return Hears(1f, FakeEar.Speech());
            Assert.IsTrue(_ear.IsOpen);
            yield return Keys(Key.Space);
            yield return Frames(5);
            Assert.AreEqual((false, TerminalState.Ready), (_ear.IsOpen, _app.Terminal.State));
            yield return Keys();
            yield return Until(() => Printed().Contains("nothing was sent. Hold Space again to speak."), "that it was no wish");

            Assert.AreEqual(asked, _server.All.Count, "somebody was asked");
            CollectionAssert.AreEqual(files, Files(), "something was written");
            using (var log = new StreamReader(new FileStream(SessionLog.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
            {
                log.BaseStream.Seek(told, SeekOrigin.Begin);
                StringAssert.DoesNotContain("\"voice\"", log.ReadToEnd());
            }

            // and now it is one
            yield return Keys(Key.Space);
            Assert.IsTrue(_ear.IsOpen && _app.Voice.Recording);
            for (float until = Time.time + 0.6f; Time.time < until;) { _ear.Hears(0.05f, FakeEar.Speech()); yield return null; }
            yield return Keys(Key.Space, Key.H);
            Assert.IsTrue(_app.Voice.Recording, "nobody tries it while they speak");
            yield return Keys();
            yield return Until(() => !_app.Voice.Recording, "the end of it");
            yield return Until(() => Turns.Count == 1, "the wish");
            Assert.IsFalse(_ear.IsOpen);
            Turns[0].Answer(200, Done);
        }

        [UnityTest]
        public IEnumerator SilenceIsSaidAndWhoHoldsSomethingIsToldOfThat()
        {
            yield return Press(Key.H);
            float began = Time.time;
            yield return Until(() => !_ear.IsOpen, "the end of it");
            Assert.Greater(Time.time - began, 3f);
            yield return Until(() => Printed().Contains("I hear nothing.") && Printed().Contains("Press H to try again."), "what is wrong");
            QuestLobbyTests.Pictured(_app.Rig.Cam, "microphone-alone-3-silence");
            Assert.AreEqual((TerminalState.Ready, true), (_app.Terminal.State, _app.Voice.enabled));

            _app.ResetEverything("test");
            yield return Press(Key.H);
            Assert.IsTrue(_ear.IsOpen);
            _app.ResetEverything("test");
            yield return Frames(2);
            Assert.AreEqual((false, true), (_ear.IsOpen, _app.Voice.enabled));

            // away from it, by whichever way, and also while it is played
            foreach (string away in new[] { "OnApplicationFocus", "OnApplicationPause" })
                foreach (bool plays in new[] { false, true })
                {
                    yield return Press(Key.H);
                    if (plays) { yield return Hears(3.5f, FakeEar.Speech()); yield return Press(Key.H); }
                    Assert.AreEqual((!plays, plays ? "plays" : "is silent"), (_ear.IsOpen, Speaker()));
                    _app.Trial.SendMessage(away, away == "OnApplicationPause");
                    Assert.AreEqual((false, "is silent"), (_ear.IsOpen, Speaker()), away);
                    _app.Trial.SendMessage(away, away != "OnApplicationPause");
                    yield return Frames(2);
                    Assert.IsTrue(_app.Voice.enabled);
                }

            int opened = _ear.Opened;
            Play("{\"op\":\"give\",\"id\":\"lamp\",\"asset\":\"tactical_flashlight\"}");
            yield return Frames(3);
            Prop lamp = _app.World.Props.All.Single(p => p.GroupId == "lamp");
            lamp.Floating = false;
            lamp.Body.isKinematic = true;
            lamp.transform.position = lamp.Body.position = _app.Rig.RightHand.position;
            Physics.SyncTransforms();
            yield return Keys(Key.E);
            yield return Until(() => _app.Rig.RightGrabber.Held == lamp, "the lamp in the hand");
            yield return Keys(Key.E, Key.H);
            Assert.AreEqual(opened, _ear.Opened);
            Assert.IsNotNull(_app.Help.Shown(true));
        }
    }
}
