using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    public sealed partial class HostedRunTests
    {
        bool? _quietBeforeVoice;

        [TearDown]
        public void RestoreVoiceSetting()
        {
            if (_quietBeforeVoice is bool quiet) ImagineApp.Quiet = quiet;
            _quietBeforeVoice = null;
        }

        [UnityTest, Explicit("started by hand: scripts/check.sh hosted")]
        [Timeout(300000)]
        public IEnumerator ACharacterIsHeardAfterTheHeadsetFetchesTheVoice([Values(false, true)] bool spare)
        {
            yield return Meets(spare, new[] { "{'op':'sky','preset':'morning','t':0.1}", "{'op':'terrain','type':'flat','t':0.1}",
                "{'op':'spawn','id':'guide','asset':'knight','name':'Guide','behavior':'still','at':[-1,0,4]}" }, voiceSample: true);
            _quietBeforeVoice = ImagineApp.Quiet;
            ImagineApp.Quiet = false;
            HostedVoices.Of(_play.Lines, _link);
            yield return Until(() => _follower.World.Play.Speaker("guide") != null, "the guide did not reach the headset");
            _play.Terminal.SetCollapsed(true);

            Dictionary<string, object> fixture = Hosted.Shared("hosted-voice"), spoken = fixture.Under("event");
            var statement = new Dictionary<string, object>(spoken) { ["op"] = "speak" };
            statement.Remove("act");
            var ask = _play.Lines.Asks;
            string requested = null, address = null;
            bool answered = false;
            _play.Lines.Asks = (words, voice, done) => ask(words, voice, url =>
            {
                (requested, address, answered) = (words, url, true);
                done(url);
            });
            string macWords = null, headsetWords = null;
            _real.World.Play.Spoke += (_, words, _) => macWords = words;
            _follower.World.Play.Spoke += (_, words, _) => headsetWords = words;
            _real.Authority.Play(Statement.Wrap(statement), OwnWorld.Wish, 1);
            Assert.AreEqual(spoken.Text("text"), macWords, "the Mac did not speak the line");
            yield return Until(() => headsetWords == macWords, "the speech did not arrive at the headset");
            yield return Until(() => answered, "the character's speech did not reach the voice service", 18.0);
            Assert.AreEqual(fixture.Under("request").Text("text"), requested);
            StringAssert.EndsWith(".wav", address, "the service did not offer the scripted WAV");
            float seconds = Statement.Wrap(fixture).Num("seconds");
            AudioSource heard = null;
            yield return Until(() =>
            {
                heard = UnityEngine.Object.FindObjectsByType<AudioSource>(FindObjectsSortMode.None)
                    .FirstOrDefault(source => source.name == "Speech" && source.isPlaying && source.clip != null && Mathf.Abs(source.clip.length - seconds) < 0.02f);
                return heard != null;
            }, "the headset did not play the WAV from the service", 25.0);
            Assert.Less(Vector3.Distance(heard.transform.position, _follower.World.Play.Speaker("guide").position + Vector3.up * 1.5f), 0.5f);
            HostedPlayTests.Photo(_rig, spare ? "spare" : "websocket", "hosted-voices");
        }
    }
}
