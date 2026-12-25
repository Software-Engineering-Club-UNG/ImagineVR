using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>What the builder says that is not of the world, but of what is kept on this headset: saves and preferences.</summary>
    public sealed partial class HostedPlayTests
    {
        [UnityTest]
        public IEnumerator WhatTheySayOfTheirSavesAndWhatTheyPreferIsDoneOnThisHeadset()
        {
            var kept = new List<(string, bool)>();
            var brought = new List<string>();
            _play.Types = (text, _) => "p1";
            _play.Saved = () => new List<string> { "My Castle", "beach" };
            _play.Keeps = (name, over) => { kept.Add((name, over)); return "s"; };
            _play.Brings = name => { brought.Add(name); return "b"; };
            yield return Enters("{'op':'sky','preset':'day','t':0.1}");
            void Says(params object[] line) => _play.Hears(new WishNotice { Request = "p1", Line = Hosted.Said(line) });
            _play.Type("something");
            yield return Frames(2);
            Assert.IsNull(_play.Preferences.Header());

            Says("op", "saves", "act", "save", "name", "tower");
            Says("op", "saves", "act", "save", "name", "my castle");
            Says("op", "saves", "act", "load", "name", "Beach");
            CollectionAssert.AreEqual(new[] { ("tower", false), ("My Castle", true) }, kept);
            Assert.AreEqual("beach", brought.Single());
            Says("op", "saves", "act", "load", "name", "moon");
            yield return Reads("There is no save called \"moon\". Saved on this headset (2): My Castle, beach.");
            Assert.AreEqual(1, brought.Count);

            Says("op", "note", "text", "the roof is a little lower than you asked for");
            yield return Reads("the roof is a little lower than you asked for");

            Says("op", "prefs", "act", "add", "text", "worlds at night");
            yield return Reads("kept for every place: worlds at night");
            StringAssert.Contains("worlds at night", _play.Preferences.Header(), "it goes with the next wish");
            StringAssert.Contains("worlds at night", new Preferences(System.IO.Path.Combine(ImagineApp.Data, "preferences.json"), _ => { }).Header(), "and is there when they play alone");
            Says("op", "prefs", "act", "clear");
            Assert.IsNull(_play.Preferences.Header());
        }
    }
}
