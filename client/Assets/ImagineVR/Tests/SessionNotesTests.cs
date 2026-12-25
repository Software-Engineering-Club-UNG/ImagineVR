using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// What a session shows on the Mac (#324): its notes, the way from a note to its place, and the switch for the AI that writes them, by the keyboard as
    /// somebody would. What the service says is out of shared/desktop-notes.json and shared/hosted-review.json, which the service is held to as well.
    /// </summary>
    public sealed class SessionNotesTests : OnHost
    {
        PlayedService _played;
        Func<DateTimeOffset, DateTimeOffset> _hereBefore;
        Dictionary<string, object> _said, _review, _choices, _notes;
        List<object> _sessions, _items;
        (int, string)? _no;
        readonly List<string> _copies = new List<string>();

        [SetUp]
        public void Play()
        {
            _hereBefore = HostWords.Here;
            HostWords.Here = at => at.ToOffset(TimeSpan.FromHours(-5));
            _said = Hosted.Shared("desktop-notes");
            _review = Hosted.Shared("hosted-review");
            _notes = _said.Under("made");
            _no = null;
            _copies.Clear();
            _choices = MiniJson.ParseObject("{\"revision\":1,\"by\":\"openrouter\",\"preset\":\"balanced\",\"ceiling\":null,\"problems\":[],\"presets\":[],\"optional\":{},\"models\":{\"builder\":" +
                "{\"id\":\"a/b\",\"name\":\"Some Model\",\"chosen\":false,\"price\":{\"in\":0.1,\"out\":0.5},\"state\":\"offered\"}}}");
            _choices["notes"] = _said.Under("settings");
            _sessions = Enumerable.Range(0, 8).Select(i => (object)MiniJson.ParseObject("{\"session_id\":\"" + (i == 0 ? _notes.Text("session_id") : "00000000000000a" + i) + "\",\"began_utc_ms\":" + (1798164000000L - i * 86400000L) +
                ",\"ms\":" + (1260000 - i * 60000) + ",\"markers\":" + i % 2 + ",\"now\":false,\"notes\":" + (i == 0 ? "true" : "false") + "}")).ToList();
            _items = Enumerable.Range(0, 12).Select(i => (object)MiniJson.ParseObject("{\"kind\":\"event\",\"id\":\"line-" + i + "\",\"ms\":[" + i * 1000 + "," + i * 1000 + "],\"role\":\"host\",\"event\":\"event_" + i + "\",\"error\":false,\"slow\":false}")).ToList();
            _played = new PlayedService();
            _played.Answers["GET /control/settings"] = _ => (200, MiniJson.Serialize(_choices));
            _played.Answers["POST /control/settings"] = request =>
            {
                if (_no != null) return _no;
                _choices.Under("notes")["on"] = MiniJson.ParseObject(request.Body).Yes("notes");
                return (200, MiniJson.Serialize(_choices));
            };
            _played.Answers["GET /control/reviews"] = _ => (200, MiniJson.Serialize(new Dictionary<string, object> { ["sessions"] = _sessions, ["more"] = 0.0 }));
            _played.Answers["GET /control/review"] = _ => (200, MiniJson.Serialize(_review.Under("overview")));
            _played.Answers["GET /control/review/events"] = Page;
            _played.Answers["GET /control/notes"] = _ => (200, MiniJson.Serialize(_notes));
            _played.Answers["POST /control/notes"] = _ =>
            {
                if (_no != null) return _no;
                _notes = _said.Under("making");
                return (200, MiniJson.Serialize(_notes));
            };
            HostApp.Made = _played.Service;
        }

        [TearDown]
        public void Stop()
        {
            HostWords.Here = _hereBefore;
            Close();
            _played.Dispose();
        }

        /// <summary>As the service answers `at`: the page begins five items before it, or is the first one and says that it wasn't found.</summary>
        (int, string)? Page(FakeServer.Request request)
        {
            string at = request.Path.Split('?', '&').FirstOrDefault(each => each.StartsWith("at="))?.Substring(3);
            int found = _items.FindIndex(each => ((Dictionary<string, object>)each).Text("id") == at);
            var said = new Dictionary<string, object> { ["total"] = 431.0, ["next"] = null, ["items"] = _items.Skip(Math.Max(0, found - 5)).ToList() };
            if (at != null) said["found"] = found >= 0;
            return (200, MiniJson.Serialize(said));
        }

        void Becomes(Dictionary<string, object> notes) => _played.Now(() => _notes = notes);

        static Dictionary<string, object> With(Dictionary<string, object> notes, string name, object value) => new Dictionary<string, object>(notes) { [name] = value };

        IEnumerator At(HostPage page)
        {
            yield return OpenAtHome();
            Screens.Copy = _copies.Add;
            yield return Until(() => _host.Service.Choices != null, "it is up");
            Screens.Go(page);
            yield return Frames(2);
        }

        IEnumerator Choose(string button)
        {
            for (int i = 0; Screens.Focus != Button(button); i++)
            {
                Assert.Less(i, 20, button + " can't be reached");
                yield return Press(Key.Tab);
                Assert.IsTrue(Screens.Focus.Marked);
            }
            yield return Press(Key.Enter);
        }

        bool There(string button) => Screens.Order.Any(each => each.name == button);
        string[] Posted => _played.Http.All.Where(each => each.Method == "POST" && !each.Path.StartsWith("/control/key")).Select(each => each.Path + " " + each.Body).ToArray();

        [UnityTest]
        public IEnumerator ASessionShowsItsNotesFirstAndEachLeadsToItsPlace()
        {
            string there = (string)((List<object>)_notes.Each("notes").First().Get("evidence"))[0];
            ((Dictionary<string, object>)_items[8])["id"] = there;
            yield return At(HostPage.Review);
            yield return UntilRead("Notes by claude-haiku-5\\.5, \\$0\\.0041 · 2 moments liked");
            foreach (string said in new[] { "24 Dec, 21:00", "21 min", "20 min · 1 mark", "The door was there four seconds before it could be opened", "hurt play · 3 of 5", "hands and use · 3 of the last 5 sessions · 3 times, 3:04 to 3:08",
                "Three tries were refused with not_ready before one worked.", "A guess: The door is shown when it is placed and not when it is ready.", "Next: Compare first_shown and usable for that wish." }) StringAssert.Contains(said, Read());
            Assert.IsFalse(Read().Contains(_notes.Text("session_id")), "nobody knows a session by its number");
            foreach (TMPro.TextMeshProUGUI text in Button("Sessions").GetComponentsInChildren<TMPro.TextMeshProUGUI>())
            {
                text.ForceMeshUpdate();
                Assert.IsFalse(text.isTextTruncated, "not all of it is there: " + text.text);
            }

            // the arrows go through them
            yield return Press(Key.Tab);
            while (Screens.Focus.name != "Session notes") yield return Press(Key.Tab);
            yield return Press(Key.DownArrow);
            yield return UntilRead("saves · 1 of the last 5 sessions · once, at 15:02");
            StringAssert.DoesNotContain("A guess", Read());
            yield return Press(Key.UpArrow);

            yield return Press(Key.Enter);
            yield return UntilRead("Timeline · 431 items.*event_3.*event_8");
            StringAssert.Contains("at=" + there, _played.Http.All.Last(each => each.Path.StartsWith("/control/review/events")).Path);
            Assert.AreEqual("Timeline", Screens.Focus.name.Split(' ')[0]);
            Assert.AreEqual(5, ((HostList)Screens.Order.Single(each => each.name == "Timeline" && each is HostList)).At, "it is the one that is marked");
            StringAssert.DoesNotContain("event_2", Read());
            yield return Choose("Notes");
            yield return UntilRead("The door was there four seconds");
            Assert.IsEmpty(Posted, "to look asks for nothing");
        }

        [UnityTest]
        public IEnumerator APlaceThatIsGoneIsNoError()
        {
            yield return At(HostPage.Review);
            yield return UntilRead("The door was there");
            yield return Choose("In the timeline");
            yield return UntilRead("That isn't in the timeline any more\\. This is how it begins.*event_0");
            yield return Choose("Errors");
            yield return UntilRead("Timeline · 431 items · errors");
        }

        [UnityTest]
        public IEnumerator AllOfThemAreCopiedAsOnePage()
        {
            yield return At(HostPage.Review);
            yield return UntilRead("The door was there");
            yield return Choose("Copy for an agent");
            yield return UntilRead("Copied\\. Paste it to whoever mends ImagineVR");
            CollectionAssert.AreEqual(new[] { _notes.Text("page") }, _copies);
        }

        [UnityTest]
        public IEnumerator TheyAreMadeOnlyBecauseSomebodyPressedAndAppearByThemselves()
        {
            _notes = _said.Under("none");
            _choices.Under("notes")["on"] = true;
            yield return At(HostPage.Review);
            yield return UntilRead("There are no notes of this session.*Making them asks the AI once\\. At most \\$0\\.012 for each session");
            for (int i = 0; i < 30; i++) { _time += 1.0; yield return null; }
            Assert.IsEmpty(Posted, "nobody pressed for them");

            _no = (409, "{\"code\":\"busy\",\"message\":\"Notes are being made already. Try it again in a moment.\"}");
            yield return Choose("Make notes");
            yield return UntilRead("Notes are being made already");
            _no = null;
            yield return Choose("Make notes");
            yield return UntilRead("The notes are being made\\.");
            Assert.IsFalse(There("Make notes"));
            Assert.AreEqual("/control/notes {\"session_id\":\"" + _said.Under("none").Text("session_id") + "\"}", Posted.Last());
            Becomes(_said.Under("made"));
            yield return UntilRead("The door was there four seconds");
            Assert.AreEqual(2, Posted.Length);
            yield return Choose("Make notes");
            yield return UntilRead("The notes are being made\\.");
            Assert.AreEqual(3, Posted.Length, "again, for whoever asks for it");
        }

        [UnityTest]
        public IEnumerator WhyNoAiWroteThemIsSaid()
        {
            yield return At(HostPage.Review);
            foreach (string why in new[] { "off", "no_key", "limit", "price_unknown", "claude_not_listening", "wish_first", "failed", "bad_answer", "something_newer" })
            {
                Becomes(With(_said.Under("without_ai"), "why", why));
                yield return Choose("Refresh");
                yield return UntilRead(System.Text.RegularExpressions.Regex.Escape(ReviewSheet.Without(why)) + "|" + System.Text.RegularExpressions.Regex.Escape(ReviewSheet.Without(why)).Replace("\\ ", "\\s"));
                StringAssert.Contains("Something done by hand was refused: it was not there any more", Read());
                StringAssert.Contains("hands and use · once, at 3:04", Read(), "there is only one session, so nothing is said of others");
                Whole(why + ": ");
            }
            Assert.AreEqual(9, new[] { "off", "no_key", "limit", "price_unknown", "claude_not_listening", "wish_first", "failed", "bad_answer", "something_newer" }.Select(ReviewSheet.Without).Distinct().Count());

            Becomes(_said.Under("calm"));
            yield return Choose("Refresh");
            yield return UntilRead("Nothing went wrong and nothing was marked\\. Nobody was asked");
            foreach (string none in new[] { "Make notes", "Copy for an agent", "In the timeline" }) Assert.IsFalse(There(none), none);
            Becomes(With(_said.Under("made"), "words", true));
            yield return Choose("Refresh");
            yield return UntilRead("Some of the player's words went along");

            Becomes(_said.Under("none"));
            _played.Now(() => ((Dictionary<string, object>)_sessions[0])["now"] = true);
            yield return Choose("Refresh");
            yield return UntilRead("This session is going on\\. Its notes are made when it is over");
            Assert.IsFalse(There("Make notes"));
            StringAssert.Contains("going on", Read());
        }

        /// <summary>It is off until somebody switches it on, and what it may cost is beside it wherever that can be done.</summary>
        [UnityTest]
        public IEnumerator TheSwitchIsWhereSomebodyLooksWithItsPriceBesideIt([Values(HostPage.Review, HostPage.Settings, HostPage.Builder)] HostPage page)
        {
            _played.Now(() => _played.Builds("set", "ready", null, "Ready."));
            yield return OpenAtHome();
            yield return Until(() => _host.Service.Choices != null, "it is up");
            if (page == HostPage.Builder)
            {
                bool given = false;
                _host.Service.UseKey("sk-or-test-1234", false, (_, __) => given = true);
                yield return Until(() => given, "a key");
            }
            Screens.Go(page);
            yield return UntilRead("\\[ \\] Notes by AI  off");
            StringAssert.Contains("At most $0.012 for each session", Read().Replace("\n", " "));
            Assert.IsEmpty(Posted, "nobody pressed for it");
            _no = (409, "{\"code\":\"refused\",\"message\":\"No.\",\"problems\":[{\"field\":\"revision\",\"code\":\"changed_since\",\"message\":\"Read them again.\"}]}");
            yield return Choose("Notes by AI");
            yield return UntilRead("Something was changed elsewhere meanwhile");
            _no = null;
            yield return Choose("Notes by AI");
            yield return UntilRead("\\[x\\] Notes by AI  on");
            Assert.AreEqual("/control/settings {\"notes\":true,\"revision\":1}", Posted.Last());
            yield return Choose("Notes by AI");
            yield return UntilRead("\\[ \\] Notes by AI  off");
            Assert.AreEqual("/control/settings {\"notes\":false,\"revision\":1}", Posted.Last());

            _played.Now(() => _choices.Under("notes")["at_most"] = null);
            _host.Service.ReadChoices();
            yield return UntilRead("What it costs isn't known");
            Whole(page + ": ");
            if (page == HostPage.Builder) yield break;
            _played.Now(() => _choices["by"] = "claude");
            _host.Service.ReadChoices();
            yield return UntilRead("No bill: it uses your Claude\\splan");
            Whole(page + " with Claude: ");
        }

        /// <summary>From the fourth session on they are below what can be seen, and the mark goes with the keys.</summary>
        [UnityTest]
        public IEnumerator AListGoesWhereTheKeysGo([Values(HostPage.Review, HostPage.Export)] HostPage page)
        {
            _played.Now(() => ((Dictionary<string, object>)_sessions[0])["now"] = true);
            yield return At(page);
            yield return UntilRead("24 Dec, 21:00.*going on.*23 Dec, 21:00.*20 min · 1 mark");
            const string last = "17 Dec, 21:00";
            HostList list = Screens.Order.OfType<HostList>().First();
            while (Screens.Focus != list) yield return Press(Key.Tab);
            for (int i = 0; i < 7; i++) yield return Press(Key.DownArrow);
            yield return Until(() => Shown(list).Last().Contains(last) && Shown(list).Last().StartsWith(">"), "the last of them, marked: " + string.Join(" / ", Shown(list)));
            Assert.AreEqual(7, list.At);
        }

        static string[] Shown(HostList list) => list.transform.Find("View").Cast<Transform>().Where(row => row.gameObject.activeSelf).OrderByDescending(row => ((RectTransform)row).anchoredPosition.y)
            .Select(row => string.Join(" ", row.GetComponentsInChildren<TMPro.TextMeshProUGUI>().Select(text => text.text))).ToArray();

        [UnityTest]
        public IEnumerator NothingOfTheNotesIsCutOffWithTheLongestThatTheyMaySay()
        {
            string Long(int letters) => string.Concat(Enumerable.Repeat("refused again while it was seen ", 12)).Substring(0, letters);
            Dictionary<string, object> most = With(_notes, "words", false);
            most["notes"] = Enumerable.Range(0, 5).Select(i => (object)new Dictionary<string, object>(_notes.Each("notes").First())
                { ["title"] = Long(120), ["what"] = Long(299) + ".", ["likely"] = Long(299) + ".", ["next"] = Long(299) + ".", ["times"] = 99.0, ["first_ms"] = 2584000.0, ["last_ms"] = 3588000.0, ["every_ms"] = 61000.0 }).ToList();
            _notes = most;
            yield return At(HostPage.Review);
            yield return UntilRead("Next: ");
            Assert.AreEqual(4, Read().Split(new[] { Long(299) + "." }, StringSplitOptions.None).Length, "all three can be read to their end");
            _notes = With(most, "words", true);        // (one line more above them: what doesn't fit then ends in dots, and is in what is copied)
            foreach (var size in new[] { new Vector2Int(1280, 720), new Vector2Int(960, 540), new Vector2Int(1440, 1080) })
            {
                yield return At(HostPage.Review);
                RenderTexture before = _host.Camera.targetTexture;
                _host.Camera.targetTexture = new RenderTexture(size.x, size.y, 24);
                if (before != null) UnityEngine.Object.DestroyImmediate(before);
                yield return UntilRead("Next: ");
                yield return Frames(3);
                Whole("at " + size + ": ");
                HostList list = (HostList)Button("Session notes");
                while (Screens.Focus != list) yield return Press(Key.Tab);
                for (int i = 0; i < 4; i++) yield return Press(Key.DownArrow);
                yield return Until(() => Shown(list).Last().StartsWith(">"), "the fifth, marked");
                yield return Choose("Overview");
                yield return Frames(2);
                Whole("the figures at " + size + ": ");
                yield return Choose("In the timeline", "Notes");
                yield return UntilRead("Timeline ·");
                Whole("the timeline at " + size + ": ");
            }
        }

        IEnumerator Choose(string button, string after)
        {
            yield return Choose(after);
            yield return Frames(2);
            yield return Choose(button);
        }
    }
}
