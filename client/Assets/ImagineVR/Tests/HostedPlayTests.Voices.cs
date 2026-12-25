using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>What the headset hears of what is said in the Mac's world, by the rules of who plays alone (DialogueTests).</summary>
    public sealed partial class HostedPlayTests
    {
        const string Guide = "{'op':'spawn','id':'guide','asset':'knight','name':'Guide','behavior':'still','at':[-2,0,5]}",
            Bess = "{'op':'spawn','id':'bess','asset':'knight','name':'Bess','behavior':'still','at':[2,0,5]}";

        readonly List<(string Text, string Voice, Action<string> Says)> _spoken = new List<(string, string, Action<string>)>();
        readonly List<(string Url, Func<bool> Wanted, Action<AudioClip> Got)> _fetched = new List<(string, Func<bool>, Action<AudioClip>)>();
        readonly List<(string Name, Vector3 At, AudioSource Source)> _voices = new List<(string, Vector3, AudioSource)>();

        /// <summary>Somebody can speak, whenever the test says so, and what is heard is noted.</summary>
        void Speaking()
        {
            ImagineApp.Quiet = false;
            _spoken.Clear();
            _fetched.Clear();
            _voices.Clear();
            _play.Lines.Asks = (text, voice, says) => { _spoken.Add((text, voice, says)); return Nothing(); };
            _play.Lines.Gets = (url, seconds, wanted, got) => { _fetched.Add((url, wanted, got)); return Nothing(); };
            _play.StartCoroutine(Listening());
        }

        static IEnumerator Nothing() { yield break; }

        IEnumerator Listening()
        {
            while (true)
            {
                foreach (AudioSource source in Object.FindObjectsByType<AudioSource>(FindObjectsSortMode.None))
                    if (source.isPlaying && source.clip != null && source.name is "Speech" or "Voiceover" && !_voices.Exists(each => each.Source == source && each.Name == source.clip.name))
                        _voices.Add((source.clip.name, source.transform.position, source));
                yield return null;
            }
        }

        string Order => string.Join(", ", _voices.Select(each => each.Name));

        static AudioClip Sounds(string name, float seconds = 0.3f)
        {
            AudioClip clip = AudioClip.Create(name, (int)(8000 * seconds), 1, 8000, false);
            clip.SetData(Enumerable.Range(0, clip.samples).Select(i => i % 40 < 20 ? 0.01f : -0.01f).ToArray(), 0);
            return clip;
        }

        /// <summary>The voice of that line is there.</summary>
        void Comes(string text, float seconds = 0.3f)
        {
            _spoken.Single(each => each.Text == text).Says("/v1/audio/" + text);
            _fetched.Single(each => each.Url.EndsWith(text)).Got(Sounds(text, seconds));
        }

        void Once(params object[] what) => _play.Follower.Commit(new HostedCommit
        {
            G = _g, Rev = ++_rev, Tick = 10 * _rev, Acts = new List<object>(), Changes = new List<object>(), Events = new List<object> { Hosted.Said(what) }
        });

        Vector3 Mouth(string id) => _play.Follower.World.Play.Speaker(id).position + Vector3.up * 1.5f;
        static bool Bubble(string text) => Object.FindObjectsByType<TextMeshPro>(FindObjectsSortMode.None).Any(each => Plain(each.text).Contains(text));
        IEnumerator Hears(Func<bool> done, string what) => PlayedService.Until(() => { _play.Tick(Time.deltaTime, true); return done(); }, what);

        [UnityTest]
        public IEnumerator WhatIsSaidThereIsHeardFromWhoSaysItInTheOrderItWasSaid()
        {
            Speaking();
            yield return Enters(Place, Guide, Bess);
            yield return Frames(3);
            Once("act", "speak", "id", "guide", "text", "What has roots?", "voice", "old");
            Once("act", "speak", "id", "bess", "text", "A mountain!", "voice", "warm");
            Once("act", "speak", "text", "Said nobody.", "voice", "narrator", "audio", "http://mac/v1/audio/Said nobody.");
            CollectionAssert.AreEqual(new[] { ("What has roots?", "old"), ("A mountain!", "warm") }, _spoken.Select(each => (each.Text, each.Voice)), "each is asked for once, and not what was made with the answer");
            yield return Frames(2);
            Assert.IsTrue(Bubble("What has roots?") && Bubble("A mountain!"), "the words are up at once");

            Comes("A mountain!");
            _fetched.Single(each => each.Url.EndsWith("Said nobody.")).Got(Sounds("Said nobody."));
            yield return Waits(0.4f);
            Assert.AreEqual("", Order, "they wait for the riddle");
            Comes("What has roots?");
            yield return Hears(() => _voices.Count == 3, "not all three are heard");
            Assert.AreEqual("What has roots?, A mountain!, Said nobody.", Order);
            Assert.Less(Vector3.Distance(_voices[0].At, Mouth("guide")), 0.5f);
            Assert.Less(Vector3.Distance(_voices[1].At, Mouth("bess")), 0.5f);
            Assert.Less(Vector3.Distance(_voices[2].At, _rig.Head.position), 1f, "whoever tells the story is close by");

            // what somebody calls out in passing waits for nobody
            Once("act", "speak", "id", "guide", "text", "One more.");
            Once("act", "speak", "id", "bess", "text", "Fresh bread!", "passing", true);
            Comes("Fresh bread!");
            yield return Hears(() => _voices.Count == 4, "it waits for the story");
            StringAssert.EndsWith("Fresh bread!", Order);

            // and where nothing can speak there is a babble, from where they stand
            int babbles = Babbles();
            _spoken.Single(each => each.Text == "One more.").Says(null);
            yield return Hears(() => Babbles() > babbles, "nothing is heard at all");
        }

        static int Babbles() => Object.FindObjectsByType<AudioSource>(FindObjectsSortMode.None).Count(each => each.isPlaying && each.clip != null && each.clip.name.Contains("babble"));

        [UnityTest]
        public IEnumerator NothingIsHeardTwiceAfterTheLineWasLostAndNothingOfAWorldThatIsGone()
        {
            Speaking();
            yield return Enters(Place, Guide, Bess);
            yield return Frames(3);
            Once("act", "speak", "id", "guide", "text", "First.");
            Once("act", "speak", "id", "bess", "text", "Second.");
            Comes("First.", 0.2f);
            yield return Hears(() => _voices.Count == 1, "the first is not heard");

            // the same world is fetched once more: what was still to be heard is
            yield return Enters(Place, Guide, Bess);
            Assert.AreEqual(2, _spoken.Count, "something is asked for again");
            Comes("Second.");
            yield return Hears(() => _voices.Count == 2, "the second is lost");
            Assert.AreEqual("First., Second.", Order);
            Assert.Less(Vector3.Distance(_voices[1].At, Mouth("bess")), 0.5f);

            // another one
            Once("act", "speak", "id", "guide", "text", "Third.");
            Once("act", "speak", "id", "guide", "text", "Fourth.");
            Comes("Third.", 5f);
            yield return Hears(() => _voices.Count == 3, "the third is not heard");
            _g = 2;
            yield return Enters(Place, Guide);
            Assert.IsFalse(_voices[2].Source != null && _voices[2].Source.isPlaying, "it is still heard");
            yield return Frames(2);
            Assert.IsFalse(_voices[2].Source, "the old source was left in the scene");
            _spoken.Single(each => each.Text == "Fourth.").Says("/v1/audio/Fourth.");
            Assert.AreEqual(3, _fetched.Count, "a voice is fetched that nobody will hear");
            yield return Waits(0.4f);
            Assert.AreEqual(3, _voices.Count);

            // what is cleared away, and what is stopped
            Once("act", "speak", "id", "guide", "text", "Fifth.");
            Comes("Fifth.", 5f);
            yield return Hears(() => _voices.Count == 4, "the next world is silent");
            Commit("c", "put", "s", Hosted.Said("op", "clear"), "by", null);
            yield return Frames(2);
            Assert.IsFalse(_voices[3].Source, "the scene is gone, and is still heard");
            _play.Hears(Is(First, "building"));
            _play.Hears(new WishNotice { Request = First, Line = Hosted.Said("op", "say", "text", "There it is.", "audio", "http://mac/v1/audio/There it is.") });
            _fetched.Last().Got(Sounds("There it is.", 5f));
            yield return Hears(() => _voices.Count == 5, "the builder is silent");
            Assert.IsTrue(_voices[4].Source.isPlaying);
            yield return Press(Key.Escape);
            Assert.IsFalse(_voices[4].Source.isPlaying, "they said stop");
        }
    }
}
