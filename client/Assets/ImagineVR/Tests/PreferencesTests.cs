using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>What the player prefers in every place: the list on this headset, how it is changed, and that it is nowhere else.</summary>
    public sealed class PreferencesTests : InApp
    {
        const string Short = "{\"op\":\"prefs\",\"act\":\"add\",\"text\":\"short explanations\"}", NoCombat = "{\"op\":\"prefs\",\"act\":\"add\",\"text\":\"no combat\",\"firm\":true}";
        const string Both = "{\"soft\":[\"short explanations\"],\"firm\":[\"no combat\"]}";

        readonly List<string> _notes = new List<string>();
        string File1 => Path.Combine(ImagineApp.Data, "one", "preferences.json");

        Preferences Opened(string path = null)
        {
            _notes.Clear();
            return new Preferences(path ?? File1, _notes.Add);
        }

        static void Say(Preferences kept, string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            kept.Handle(s);
        }

        static string Act(string act, string text = null, string to = null)
            => "{\"op\":\"prefs\",\"act\":\"" + act + "\"" + (text != null ? ",\"text\":\"" + text + "\"" : "") + (to != null ? ",\"to\":\"" + to + "\"" : "") + "}";

        string Told => _notes[_notes.Count - 1];

        [Test]
        public void WhatIsKeptIsThereTheNextTimeAndIsToldAtTheStart()
        {
            Preferences kept = Opened();
            Assert.IsNull(kept.Header(), "nothing is sent for one who has said nothing");
            kept.Offer();
            Assert.IsEmpty(_notes);
            Say(kept, Short);
            StringAssert.Contains("kept for every place: short explanations", Told);
            Say(kept, NoCombat);
            StringAssert.Contains("no combat, whatever is asked for", Told);
            Assert.AreEqual(Both, kept.Header());

            kept = Opened();
            Assert.AreEqual(Both, kept.Header(), "after a restart");
            kept.Offer();
            StringAssert.Contains("short explanations, no combat", Told);
            Assert.IsNull(Opened(Path.Combine(ImagineApp.Data, "two", "preferences.json")).Header(), "and somebody else's list is their own");
        }

        [Test]
        public void EachCanBeSeenTurnedOffChangedAndRemoved()
        {
            Preferences kept = Opened();
            Say(kept, Act("list"));
            StringAssert.Contains("nothing is kept", Told);
            Say(kept, Short);
            Say(kept, NoCombat);
            Say(kept, Act("off", "2"));
            Assert.AreEqual("{\"soft\":[\"short explanations\"]}", kept.Header(), "one that is off is not sent");
            Say(kept, Act("list"));
            StringAssert.Contains("1 short explanations; 2 no combat (whatever is asked for) (off)", Told);
            Assert.AreEqual("{\"soft\":[\"short explanations\"]}", Opened().Header(), "nor after a restart");
            Say(kept, Act("on", "combat"));
            Assert.AreEqual(Both, kept.Header());
            Say(kept, "{\"op\":\"prefs\",\"act\":\"change\",\"text\":\"no combat\",\"to\":\"no spiders\",\"firm\":true}");
            Say(kept, Act("change", "short explanations", "long explanations"));
            Assert.AreEqual("{\"soft\":[\"long explanations\"],\"firm\":[\"no spiders\"]}", kept.Header());
            Say(kept, Act("remove", "1"));
            Assert.AreEqual("{\"firm\":[\"no spiders\"]}", kept.Header());
            Say(kept, Act("off"));
            Assert.IsNull(kept.Header(), "all of them");
            Say(kept, Act("on"));
            Assert.AreEqual("{\"firm\":[\"no spiders\"]}", kept.Header());
            Say(kept, Act("clear"));
            Assert.IsNull(kept.Header());
            Assert.IsFalse(File.Exists(File1), "nothing of it is left behind");
            Assert.IsNull(Opened().Header());
        }

        [Test]
        public void WhatCouldBeAnyOfThemIsAskedAndNotGuessed()
        {
            Preferences kept = Opened();
            Say(kept, Act("add", "quiet places"));
            Say(kept, Act("add", "quiet music"));
            string was = kept.Header();
            Say(kept, Act("remove", "quiet"));
            StringAssert.Contains("1 quiet places; 2 quiet music", Told);
            StringAssert.Contains("\"remove preference 1\"", Told);
            Say(kept, Act("off", "dragons"));
            StringAssert.Contains("no such preference", Told);
            Say(kept, Act("remove", "3"));
            Assert.AreEqual(was, kept.Header());
            Say(kept, Act("add", "Quiet places"));
            Assert.AreEqual(was, kept.Header(), "said twice, kept once");
        }

        [Test]
        public void ThereIsRoomForSoManyAndTheHeaderIsPlain()
        {
            Preferences kept = Opened();
            Say(kept, Act("add", "m\u00fasica suave \u2014 \u6c34"));
            string header = kept.Header();
            foreach (char c in header) Assert.IsTrue(c >= 32 && c < 127, header);
            Assert.AreEqual("m\u00fasica suave \u2014 \u6c34", ((List<object>)MiniJson.ParseObject(header)["soft"])[0]);
            for (int i = 0; i < Preferences.Most + 5; i++) Say(kept, Act("add", "thing number " + i));
            StringAssert.Contains("no room for more", Told);
            Assert.AreEqual(Preferences.Most, ((List<object>)MiniJson.ParseObject(kept.Header())["soft"]).Count);
            kept = Opened(Path.Combine(ImagineApp.Data, "three", "preferences.json"));
            for (int i = 0; i < Preferences.Most; i++) Say(kept, Act("add", i + new string('\u6c34', 78)));
            Assert.Less(kept.Header().Length, 1601, "in letters that take six each");
            Assert.IsNotNull(Opened(Path.Combine(ImagineApp.Data, "three", "preferences.json")).Header());
        }

        [Test]
        public void AListThatCannotBeReadIsToldOfAndOneThatCannotBeWrittenToo()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File1));
            File.WriteAllText(File1, "{\"preferences\":[{\"text\":");
            Preferences kept = Opened();
            Assert.IsNull(kept.Header());
            kept.Offer();
            StringAssert.Contains("could not be read", Told);
            File.WriteAllText(File1, "{\"preferences\":[7,{\"text\":\"\"},{\"text\":\"no combat\",\"firm\":true,\"on\":true},{\"firm\":1}]}");
            Assert.AreEqual("{\"firm\":[\"no combat\"]}", Opened().Header(), "what is no preference is left out, and the rest is not");
            kept = Opened(Path.Combine(File1, "preferences.json"));       // in a folder that is a file
            Say(kept, Short);
            StringAssert.Contains("only until the app is closed", Told);
            Assert.IsNotNull(kept.Header());
        }

        static string Log()
        {
            using (var file = new FileStream(SessionLog.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(file)) return reader.ReadToEnd();
        }

        IEnumerator Ask(string text, string reply)
        {
            int before = Turns.Count;
            _app.Conductor.SubmitText(text);
            yield return Until(() => Turns.Count > before, text);
            Turns[before].Answer(200, reply + Done);
            yield return Until(() => !_app.Conductor.Busy, "the end of " + text);
        }

        [UnityTest]
        public IEnumerator TheyGoWithEachRequestAndAreInNoSavedWorldAndNoLog()
        {
            StringAssert.Contains("prefs-v1", TurnClient.Capabilities);
            yield return Ask("remember that I prefer hushed harpsichords", "{\"op\":\"prefs\",\"act\":\"add\",\"text\":\"hushed harpsichords\"}\n{\"op\":\"say\",\"text\":\"Hushed harpsichords it is.\"}\n");
            Assert.IsNull(Turns[0].Header("X-Preferences"));
            yield return Until(() => Printed().Contains("kept for every place: hushed harpsichords"), "the note of it");
            yield return Ask("never give me clowns", "{\"op\":\"prefs\",\"act\":\"add\",\"text\":\"no clowns\",\"firm\":true}\n");

            const string applied = "{\"op\":\"prefs\",\"act\":\"applied\",\"firm\":[\"no clowns\"],\"aside\":[\"hushed harpsichords\"]}\n";
            yield return Ask("a circus", applied + "{\"op\":\"think\",\"text\":\"A circus, and no clowns.\"}\n{\"op\":\"sky\",\"preset\":\"dusk\"}\n{\"op\":\"spawn\",\"id\":\"tent\",\"asset\":\"tent\",\"at\":[0,0,8]}\n{\"op\":\"say\",\"text\":\"I left out the clowns.\"}\n");
            Assert.AreEqual("{\"soft\":[\"hushed harpsichords\"],\"firm\":[\"no clowns\"]}", Turns[2].Header("X-Preferences"));
            yield return Until(() => Printed().Contains("ruled out by you: no clowns; not this once: hushed harpsichords"), "the note of it");

            string file = Path.Combine(ImagineApp.Data, "worlds", "w-circus.ndjson");
            Assert.IsTrue(_app.Saves.Save("circus"));
            yield return Until(() => File.Exists(file), "the save");
            StringAssert.Contains("\"tent\"", File.ReadAllText(file));
            string kept = _app.Saves.ForServer() + Log();
            foreach (string saved in Directory.GetFiles(Path.Combine(ImagineApp.Data, "worlds"), "*", SearchOption.AllDirectories)) kept += File.ReadAllText(saved);
            StringAssert.Contains("a circus", kept, "what else is said is in the log as ever");
            StringAssert.DoesNotContain("clown", kept);
            StringAssert.DoesNotContain("harpsichord", kept);

            // taken back once it is built, and before it is sent
            yield return Ask("I prefer marzipan, so add a tree", "{\"op\":\"spawn\",\"id\":\"tree\",\"asset\":\"oak_tree\",\"at\":[3,0,8]}\n");
            Assert.IsTrue(_app.Saves.Undo());
            yield return Until(() => Log().Contains("undone: what you asked for last"), "the undo");
            _app.Conductor.SubmitText("a windmill");
            _app.Conductor.SubmitText("I prefer nougat");
            Assert.IsTrue(_app.Conductor.Withdraw(1));
            yield return Until(() => Turns.Count == 5, "the windmill");
            Turns[4].Answer(200, Done);
            yield return Until(() => !_app.Conductor.Busy, "the end of the windmill");
            StringAssert.Contains("withdraw", Log());
            StringAssert.DoesNotContain("marzipan", Log());
            StringAssert.DoesNotContain("nougat", Log());

            _app.Client.NewSession();
            yield return Ask("a lighthouse", "");
            StringAssert.Contains("no clowns", Turns[5].Header("X-Preferences"), "a conversation that has never heard of them");
            yield return Ask("turn my preferences off", "{\"op\":\"prefs\",\"act\":\"off\"}\n");
            yield return Ask("a harbour", "");
            Assert.IsNull(Turns[7].Header("X-Preferences"));
        }
    }
}
