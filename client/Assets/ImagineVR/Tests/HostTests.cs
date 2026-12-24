using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// The host's opening and its screens (#277), with a mouse and a keyboard, and a service that a test plays. No player's app
    /// is made here: StartupTests looks at that.
    /// </summary>
    public sealed class HostTests
    {
        /// <summary>A service that is as the test says, and remembers what it was asked to mend.</summary>
        sealed class Played : IReadiness
        {
            public readonly Standing[] Is = new Standing[4];
            public readonly List<Part> Mended = new List<Part>();
            public Standing Of(Part part) => Is[(int)part];
            public void Mend(Part part) { Mended.Add(part); }
            public Played All(string state) { for (int i = 0; i < 4; i++) Is[i] = new Standing { State = state }; return this; }
        }

        HostApp _host;
        double _time;
        int _quits;
        string _data, _dataBefore;
        Func<HostService> _madeBefore;
        Keyboard _keys;
        Mouse _mouse;
        InputSettings.EditorInputBehaviorInPlayMode _focus;
        InputSettings.BackgroundBehavior _behind;
        Func<bool> _macBefore;

        [SetUp]
        public void SetUp()
        {
            _dataBefore = ImagineApp.DataFolder;
            _data = Path.Combine(Path.GetTempPath(), "imaginevr-host-tests-" + Guid.NewGuid().ToString("N"));
            ImagineApp.DataFolder = _data;
            _macBefore = HostSettings.Mac;
            HostSettings.Mac = () => false;
            _madeBefore = HostApp.Made;
            _focus = InputSystem.settings.editorInputBehaviorInPlayMode;
            _behind = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            _keys = InputSystem.AddDevice<Keyboard>();
            _mouse = InputSystem.AddDevice<Mouse>();
        }

        [TearDown]
        public void TearDown()
        {
            Close();
            Time.timeScale = 1f;
            InputSystem.RemoveDevice(_keys);
            InputSystem.RemoveDevice(_mouse);
            InputSystem.settings.editorInputBehaviorInPlayMode = _focus;
            InputSystem.settings.backgroundBehavior = _behind;
            HostSettings.Mac = _macBefore;
            HostApp.Made = _madeBefore;
            ImagineApp.DataFolder = _dataBefore;
            if (Directory.Exists(_data)) Directory.Delete(_data, true);
        }

        string SettingsFile => Path.Combine(_data, "host.json");

        void Settled(string json)
        {
            Directory.CreateDirectory(_data);
            File.WriteAllText(SettingsFile, json);
        }

        /// <summary>The app as somebody opens it, with a clock that only the test moves.</summary>
        IEnumerator Open(IReadiness readiness = null)
        {
            Close();
            _time = 0.0;
            _quits = 0;
            _host = new GameObject("Host").AddComponent<HostApp>();
            _host.Clock = () => _time;
            _host.Quit = () => _quits++;
            if (readiness != null) _host.Readiness = readiness;
            yield return Frames(2);
        }

        IEnumerator OpenAtHome(IReadiness readiness = null)
        {
            yield return Open(readiness);
            _time = Opening.Longest;
            yield return Frames(3);
            Assert.IsFalse(_host.IsOpening);
        }

        void Close()
        {
            if (_host == null) return;
            RenderTexture window = _host.Camera.targetTexture;
            _host.Camera.targetTexture = null;
            Object.DestroyImmediate(_host.gameObject);
            if (window != null) Object.DestroyImmediate(window);
        }

        static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        IEnumerator Hold(params Key[] down)
        {
            InputSystem.QueueStateEvent(_keys, new KeyboardState(down));
            yield return Frames(2);
        }

        IEnumerator Press(params Key[] down)
        {
            yield return Hold(down);
            yield return Hold();
        }

        IEnumerator Mouse(HostButton over, bool down)
        {
            var rect = (RectTransform)over.transform;
            var state = new MouseState { position = _host.Camera.WorldToScreenPoint(rect.TransformPoint(rect.rect.center)) };
            InputSystem.QueueStateEvent(_mouse, state.WithButton(MouseButton.Left, down));
            yield return Frames(2);
        }

        HostScreens Screens => _host.Screens;
        HostButton Button(string label) => Screens.Order.Single(b => b.name == label);
        static string Plain(string rich) => Regex.Replace(rich, "<[^>]*>", "");

        /// <summary>Everything that can be read on the page.</summary>
        string Read() => string.Join("\n", _host.GetComponentsInChildren<TextMeshProUGUI>().Where(t => t.canvasRenderer.GetInheritedAlpha() * t.alpha > 0.5f && t.enabled).Select(t => Plain(t.text)));

        // ------------------------------------------------------------------ the opening

        [UnityTest]
        public IEnumerator TheOpeningIsOverInThreeSecondsWhateverElseGoesOn()
        {
            yield return Open(new Played());        // which never answers
            Assert.IsTrue(_host.IsOpening);
            Assert.AreEqual("", Read().Replace(">", "").Replace(Opening.Line, "").Trim(), "a prompt in the dark, and nothing else");
            _time = Opening.Longest - 0.01;
            yield return Frames(1);
            Assert.IsTrue(_host.IsOpening);
            _time = Opening.Longest;
            yield return Frames(1);
            Assert.IsFalse(_host.IsOpening);
            Assert.AreEqual(HostPage.Home, Screens.Page);
            Assert.AreEqual(1f, Screens.Rest.alpha);

            // by the clock on the wall, with time standing still for everything else and a computer that is busy
            Close();
            Time.timeScale = 0f;
            _host = new GameObject("Host").AddComponent<HostApp>();
            _host.Readiness = new Played();
            yield return null;
            float began = Time.realtimeSinceStartup;
            Thread.Sleep(900);
            while (_host.IsOpening && Time.realtimeSinceStartup - began < 10f) { Thread.Sleep(120); yield return null; }
            Assert.Less(Time.realtimeSinceStartup - began, Opening.Longest + 0.5f, "and a frame or two, which are slow here");
        }

        [UnityTest]
        public IEnumerator WhatSkipsTheOpeningNeverReachesHome([Values("mouse", "Enter", "NumpadEnter", "Space", "Escape")] string with)
        {
            yield return Open();
            IEnumerator Down(bool down) => with == "mouse" ? Mouse(Screens.Host, down) : down ? Hold((Key)Enum.Parse(typeof(Key), with)) : Hold();
            yield return Down(true);
            Assert.IsFalse(_host.IsOpening, "at once");
            Assert.AreEqual(1f, Screens.Rest.alpha, "Home is there");
            Assert.AreSame(Screens.Host, Screens.Focus);
            yield return Frames(20);        // and it is held
            Assert.AreEqual(HostPage.Home, Screens.Page);
            yield return Down(false);
            yield return Frames(5);
            Assert.AreEqual(HostPage.Home, Screens.Page, "letting go of it is not a press either");
            yield return Down(true);        // the same again, from where it is
            yield return Down(false);
            Assert.AreEqual(with == "Escape" ? HostPage.Home : HostPage.Hosting, Screens.Page, "a fresh press is one");
        }

        [UnityTest]
        public IEnumerator WhatIsHeldWhenTheWindowComesBackIsNotForIt()
        {
            yield return OpenAtHome();
            yield return Hold(Key.Enter);
            Assert.AreEqual(HostPage.Hosting, Screens.Page);
            yield return Press(Key.Escape);
            yield return Hold();
            _host.SendMessage("OnApplicationFocus", false);
            _host.SendMessage("OnApplicationFocus", true);
            InputSystem.QueueStateEvent(_keys, new KeyboardState(Key.Space));
            yield return Frames(10);
            Assert.AreEqual(HostPage.Home, Screens.Page);
            yield return Hold();
            yield return Press(Key.Space);
            Assert.AreEqual(HostPage.Hosting, Screens.Page);
        }

        /// <summary>What is seen, as far as it can move by itself: where things are, how bright, and what they are drawn with.</summary>
        string Seen()
        {
            var all = new System.Text.StringBuilder();
            foreach (Graphic each in _host.GetComponentsInChildren<Graphic>())
            {
                float alpha = each.canvasRenderer.GetInheritedAlpha() * each.canvasRenderer.GetAlpha() * (each is TMP_Text text ? text.alpha : 1f);
                if (alpha <= 0f) continue;
                Vector3 at = each.transform.position;
                all.Append(each.name).Append(' ').Append(at.ToString("F3")).Append(each.transform.lossyScale.ToString("F4")).Append(' ').Append(alpha.ToString("F2"));
                if (each is TMP_Text letters) all.Append(' ').Append(letters.maxVisibleCharacters);
                all.Append('\n');
            }
            return all.ToString();
        }

        [UnityTest]
        public IEnumerator ReducedMotionIsAStillPicture([Values(true, false)] bool theMac)
        {
            if (theMac) HostSettings.Mac = () => true;
            else Settled("{\"reduce_motion\":true}");
            yield return Open();
            string first = Seen();
            StringAssert.Contains("Name", first);
            StringAssert.Contains(Opening.Line, Read());
            for (double t = 0.1; t < Opening.LongestStill; t += 0.23)
            {
                _time = t;
                yield return null;
                Assert.AreEqual(first, Seen(), "at " + t);
            }
            _time = Opening.LongestStill;
            yield return Frames(2);
            Assert.IsFalse(_host.IsOpening);
            first = Seen();
            _time += 0.7;
            yield return Frames(2);
            Assert.AreEqual(first, Seen(), "nor does Home");

            // and without it both do
            HostSettings.Mac = () => false;
            if (File.Exists(SettingsFile)) File.Delete(SettingsFile);
            yield return Open();
            first = Seen();
            _time = 0.7;
            yield return null;
            Assert.AreNotEqual(first, Seen());
        }

        [Test]
        public void TheCursorBreathesAndNeverFlashes()
        {
            int turns = 0;
            float before = HostLook.Breath(0f), way = 0f;
            for (int i = 1; i <= 600; i++)      // ten seconds
            {
                float now = HostLook.Breath(i / 60f);
                Assert.Less(Mathf.Abs(now - before), 0.04f, "from one frame to the next");
                if (way * (now - before) < 0f) turns++;
                if (now != before) way = now - before;
                before = now;
            }
            Assert.Less(turns, 20, "it is bright less than once in a second");
        }

        // ------------------------------------------------------------------ settings

        [UnityTest]
        public IEnumerator WhatIsChosenIsKeptAndSkipsTheOpeningNextTime()
        {
            yield return OpenAtHome();
            Assert.IsFalse(Directory.Exists(_data), "nothing is written until something is chosen");
            yield return Press(Key.Tab);
            yield return Press(Key.Enter);
            Assert.AreEqual(HostPage.Settings, Screens.Page);
            StringAssert.Contains("[ ] Skip the opening  off", Read());
            yield return Press(Key.Space);
            StringAssert.Contains("[x] Skip the opening  on", Read());
            StringAssert.Contains("[ ] Reduce motion  off", Read());
            CollectionAssert.AreEqual(new[] { "host.json" }, Directory.GetFiles(_data, "*", SearchOption.AllDirectories).Select(Path.GetFileName));

            yield return Open();
            Assert.IsFalse(_host.IsOpening);
            Assert.AreEqual(1f, Screens.Rest.alpha);
            Assert.AreSame(Screens.Host, Screens.Focus);

            // what a later version put there stays, and what cannot be read is as good as nothing
            Settled("{\"skip_opening\":true,\"later\":{\"a\":1}}");
            var settings = new HostSettings(SettingsFile) { ReduceMotion = true };
            Assert.IsTrue(settings.Keep());
            Dictionary<string, object> kept = MiniJson.ParseObject(File.ReadAllText(SettingsFile));
            CollectionAssert.AreEquivalent(new[] { "skip_opening", "later", "reduce_motion" }, kept.Keys);
            foreach (string broken in new[] { "", "{", "[1]", "{\"skip_opening\":\"yes\"}" })
            {
                Settled(broken);
                yield return Open();
                Assert.IsTrue(_host.IsOpening, broken);
            }

            // where it cannot be written, that is said, and it holds for now
            Close();
            Directory.Delete(_data, true);
            File.WriteAllText(_data, "a file, where the folder should be");
            yield return OpenAtHome();
            Screens.Go(HostPage.Settings);
            yield return Press(Key.Enter);
            StringAssert.Contains("couldn't be saved", Read());
            StringAssert.Contains("[x] Skip the opening", Read());
            File.Delete(_data);
        }

        [UnityTest]
        public IEnumerator SettingsSayThatTheMacAsksForLessMotion()
        {
            HostSettings.Mac = () => true;
            yield return OpenAtHome();
            Screens.Go(HostPage.Settings);
            yield return Frames(2);
            StringAssert.Contains("[x] Reduce motion  on", Read());
            StringAssert.Contains("System Settings", Read());
        }

        // ------------------------------------------------------------------ the keyboard

        [UnityTest]
        public IEnumerator EverythingCanBeReachedAndUsedWithTheKeyboard()
        {
            yield return OpenAtHome();
            string[] home = { "Host a session", "Settings", "Connection help", "Quit" };
            CollectionAssert.AreEqual(home, Screens.Order.Select(b => b.name));
            void At(string label)
            {
                Assert.AreEqual(label, Screens.Focus.name);
                Assert.IsTrue(Screens.Focus.Marked, "it is seen to have the focus: " + label);
                Assert.AreEqual(1, _host.GetComponentsInChildren<HostButton>().Count(b => b.Marked));
            }
            foreach (Key forward in new[] { Key.Tab, Key.DownArrow, Key.RightArrow })
                for (int i = 0; i < 4; i++) { At(home[i]); yield return Press(forward); }
            At(home[0]);
            for (int i = 3; i >= 0; i--) { yield return Press(Key.LeftShift, Key.Tab); At(home[i]); }
            for (int i = 3; i >= 0; i--) { yield return Press(i % 2 == 0 ? Key.UpArrow : Key.LeftArrow); At(home[i]); }

            var pages = new[] { HostPage.Hosting, HostPage.Settings, HostPage.Help };
            for (int i = 0; i < 3; i++)
            {
                yield return Press(i == 1 ? Key.Space : Key.Enter);
                Assert.AreEqual(pages[i], Screens.Page);
                foreach (HostButton each in Screens.Order.ToArray()) { At(each.name); yield return Press(Key.Tab); }
                if (i == 0) yield return Press(Key.Escape);
                else
                {
                    yield return Press(Key.LeftShift, Key.Tab);
                    At("Back");
                    yield return Press(Key.Enter);
                }
                Assert.AreEqual(HostPage.Home, Screens.Page);
                At(home[i]);        // where they were
                yield return Press(Key.Tab);
            }
            At("Quit");
            Assert.AreEqual(0, _quits);
            yield return Press(Key.Enter);
            Assert.AreEqual(1, _quits);

            // a click beside everything takes the focus from nothing
            InputSystem.QueueStateEvent(_mouse, new MouseState { position = new Vector2(2f, 2f) }.WithButton(MouseButton.Left));
            yield return Frames(2);
            InputSystem.QueueStateEvent(_mouse, new MouseState { position = new Vector2(2f, 2f) });
            yield return Frames(2);
            At("Quit");
        }

        // ------------------------------------------------------------------ what is ready

        /// <summary>All that docs/desktop-service.md says a part can be, and what is said of it.</summary>
        static readonly (Part Of, string State, string Code, string Word)[] Known =
        {
            (Part.Service, "starting", null, "Starting"), (Part.Service, "loading_speech", null, "Running"), (Part.Service, "ready", null, "Running"), (Part.Service, "degraded", null, "Running"),
            (Part.Service, "stopping", null, "Stopping"), (Part.Service, "failed", "wrong_catalog", "Can't start"),
            (Part.Speech, "missing", "no_weights", "Needs setup"), (Part.Speech, "loading", null, "Loading"), (Part.Speech, "ready", null, "Ready"), (Part.Speech, "failed", "library", "Not working"),
            (Part.Provider, "ready", null, "Ready to build"), (Part.Provider, "unknown", "not_asked", "Not tried yet"), (Part.Provider, "unknown", "key_accepted", "Key accepted"),
            (Part.Provider, "not_ready", "no_key", "Needs setup"), (Part.Provider, "not_ready", "key_rejected", "Needs setup"), (Part.Provider, "not_ready", "out_of_credit", "Needs setup"),
            (Part.Provider, "not_ready", "model_unavailable", "Needs setup"), (Part.Provider, "not_ready", "busy", "Not working"), (Part.Provider, "not_ready", "provider_down", "Not working"),
            (Part.Provider, "not_ready", "no_network", "Not working"), (Part.Provider, "not_ready", "too_slow", "Not working"), (Part.Provider, "not_ready", "broke_off", "Not working"),
            (Part.Headset, "closed", null, "Not connected"), (Part.Headset, "open", null, "Waiting")
        };

        [Test]
        public void EveryStateOfAPartIsToldInWords()
        {
            foreach (var (part, state, code, word) in Known)
            {
                Told told = Told.Of(part, new Standing { State = state, Code = code }, 0f);
                Assert.AreEqual(word, told.Word, part + " " + state + " " + code);
                Assert.IsNotNull(told.Message);
                Assert.AreEqual(word == "Needs setup" ? "Set up" : null, told.Button, part + " " + state + " " + code);
                told = Told.Of(part, new Standing { State = state, Code = code, Message = "As the service says.", Retry = true }, 0f);
                Assert.AreEqual("As the service says.", told.Message);
                Assert.AreEqual(word == "Needs setup" ? "Set up" : "Try again", told.Button);
                Assert.AreEqual(part == Part.Provider && state == "ready", told.Word.Contains("build"), "only a request that was built says so");
            }
            Assert.AreEqual("Stopped", Told.Of(Part.Service, new Standing { State = "failed", Retry = true }, 0f).Word);
            Assert.AreEqual("Connected", Told.Of(Part.Headset, new Standing { State = "open", Seen = 0.4f }, 0f).Word);
            Told gone = Told.Of(Part.Headset, new Standing { State = "open", Seen = 47f }, 0f);
            Assert.AreEqual("Not heard from|Last heard from 45 seconds ago.", gone.Word + "|" + gone.Message);
            StringAssert.Contains("3 minutes", Told.Of(Part.Headset, new Standing { State = "open", Seen = 200f }, 0f).Message);
            foreach (Part part in (Part[])Enum.GetValues(typeof(Part)))
            {
                Assert.AreEqual("Checking", Told.Of(part, default, Told.Patience - 0.1f).Word);
                Assert.AreEqual("No answer", Told.Of(part, default, Told.Patience).Word);
                Assert.AreEqual("Not known", Told.Of(part, new Standing { State = "rebooting_twice" }, 0f).Word, "a later service");
            }
        }

        [UnityTest]
        public IEnumerator HomeCanBeUsedThroughEveryState()
        {
            var service = new Played().All("absent");
            service.Is[0] = new Standing { State = "starting" };
            yield return OpenAtHome(service);
            string[] home = { "Host a session", "Settings", "Connection help", "Quit" };
            StringAssert.Contains("Starting", Read());
            CollectionAssert.AreEqual(home, Screens.Order.Select(b => b.name));

            // each part has a line of its own
            service.Is[0] = new Standing { State = "degraded" };
            service.Is[1] = new Standing { State = "missing", Code = "no_weights" };
            service.Is[2] = new Standing { State = "not_ready", Code = "no_key", Message = "Add a key." };
            service.Is[3] = new Standing { State = "closed" };
            yield return Frames(2);
            StringAssert.IsMatch("(?s)Service.*Running.*Speech.*Needs setup.*AI provider.*Needs setup.*Add a key\\..*Headset.*Not connected", Read());
            CollectionAssert.AreEqual(home.Concat(new[] { "Speech button", "AI provider button" }), Screens.Order.Select(b => b.name));
            for (int i = 0; i < 5; i++) yield return Press(Key.Tab);
            Assert.AreEqual("AI provider button", Screens.Focus.name);
            yield return Press(Key.Enter);
            CollectionAssert.AreEqual(new[] { Part.Provider }, service.Mended);

            // something went wrong, and can be tried again
            service.Is[0] = new Standing { State = "failed", Code = "cannot_listen", Message = "This Mac gave the service no port.", Retry = true };
            service.Is[1] = service.Is[2] = default;
            yield return Frames(2);
            StringAssert.Contains("This Mac gave the service no port.", Read());
            Assert.AreEqual(2, Regex.Matches(Read(), "Not known yet").Count, "nobody could say");
            Assert.AreSame(Screens.Host, Screens.Focus, "the button that had it is gone");
            yield return Mouse(Button("Service button"), true);
            yield return Mouse(Button("Service button"), false);
            CollectionAssert.AreEqual(new[] { Part.Provider, Part.Service }, service.Mended);

            service.All("ready");
            service.Is[3] = new Standing { State = "open", Seen = 1f };
            yield return Frames(2);
            StringAssert.Contains("Ready to build", Read());
            StringAssert.Contains("Connected", Read());
            CollectionAssert.AreEqual(home, Screens.Order.Select(b => b.name));

            // and nothing more is ever heard of any of it
            service.All(null);
            yield return Frames(2);
            StringAssert.Contains("Checking", Read());
            _time += Told.Patience;
            yield return Frames(2);
            StringAssert.Contains("No answer", Read());
            StringAssert.DoesNotContain("Ready to build", Read());
            Screens.Go(HostPage.Settings);
            yield return Press(Key.Escape);
            yield return Press(Key.Enter);
            Assert.AreEqual(HostPage.Hosting, Screens.Page);
        }

        [UnityTest]
        public IEnumerator ACopyWithoutItsServiceSaysSoAndCanBeLookedAt()
        {
            using (var server = new FakeServer { Auto = r => r.Answer(204) })
            {
                Settled("{}");
                string address = Path.Combine(_data, "imagine.json"), given = "{\"server_url\":\"" + server.Url + "\",\"app_token\":\"token\"}";
                File.WriteAllText(address, given);
                yield return OpenAtHome();
                StringAssert.IsMatch("(?s)Service.*Can't start.*is not in this copy.*Speech.*Not known yet.*AI provider.*Not known yet.*Headset.*Not in this version", Read());
                StringAssert.IsMatch(@"Version \d", Read());
                yield return Press(Key.Enter);
                StringAssert.Contains("Hosting isn't in this version yet", Read());
                yield return Press(Key.Escape);
                Screens.Go(HostPage.Help);
                yield return Frames(30);
                StringAssert.Contains("can't connect to a headset", Read());
                Assert.AreEqual(0, server.All.Count, "nobody is asked anything");
                Assert.AreEqual(given, File.ReadAllText(address));
                CollectionAssert.AreEquivalent(new[] { "host.json", "imagine.json" }, Directory.GetFileSystemEntries(_data).Select(Path.GetFileName), "and nothing is saved or logged");
            }
        }

        [UnityTest]
        public IEnumerator HomeSaysWhatTheServiceSaysAndClosingTheAppEndsIt()
        {
            using (var played = new PlayedService())
            {
                HostApp.Made = played.Service;
                played.Listens = false;
                yield return OpenAtHome();
                StringAssert.Contains("Starting", Read());
                played.Last.Said = played.Listening(played.Last);
                IEnumerator Until(string text) => PlayedService.Until(() => { _time += 0.05; return Regex.IsMatch(Read(), text); }, text);
                yield return Until("(?s)Service.*Running.*Speech.*Ready.*AI provider.*Needs setup.*There is no key for the AI provider.*Headset.*Not in this version");
                played.Last.Ended = 9;
                yield return Until("(?s)Starting again.*stopped by itself.*Not known yet");
                yield return PlayedService.Until(() => { _time += 0.05; return played.Runs.Count == 2; }, "another start");
                Assert.IsTrue(_host.MayClose(), "it goes at once, and there is nothing to wait for");
                Assert.IsTrue(played.Runs.All(run => run.Told || run.Ended != null));

                // one that takes longer: the app stays, says so, and closes when it is gone
                yield return OpenAtHome();
                PlayedService.Run slow = played.Last;
                slow.Goes = false;
                Assert.IsFalse(_host.MayClose());
                Assert.IsTrue(slow.Told);
                yield return Frames(3);
                StringAssert.Contains("Closing.", Read());
                yield return Press(Key.Enter);
                Assert.AreEqual(HostPage.Home, Screens.Page, "nothing begins any more");
                Assert.AreEqual(0, _quits);
                Assert.IsFalse(slow.Killed);
                _time += HostService.Leaving + 0.1;
                yield return Frames(2);
                Assert.IsTrue(slow.Killed);
                slow.Ended = 137;
                yield return Frames(2);
                Assert.GreaterOrEqual(_quits, 1);
                Assert.IsTrue(_host.MayClose());
            }
        }

        // ------------------------------------------------------------------ any window

        /// <summary>A display of a laptop, one with twice the dots, a wide one, one on its side, and one that says nothing of itself.</summary>
        [Test]
        public void TheFirstWindowGoesWithTheDisplay()
        {
            foreach (Vector2Int room in new[] { new Vector2Int(1440, 815), new Vector2Int(1920, 955), new Vector2Int(3024, 1890), new Vector2Int(5120, 1400), new Vector2Int(1080, 1800) })
            {
                Vector2Int size = HostApp.Fitting(room);
                Assert.IsTrue(size.x < room.x && size.y < room.y, size + " in " + room);
                Assert.IsTrue(size.x > room.x * 0.8f || size.y > room.y * 0.8f, size + " in " + room);
                Assert.AreEqual(HostApp.Width / HostApp.Height, size.x / (float)size.y, 0.01f);
            }
            Assert.AreEqual(new Vector2Int(1280, 720), HostApp.Fitting(Vector2Int.zero));
        }

        static Rect On(Camera camera, RectTransform rect)
        {
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            Vector2 low = camera.WorldToScreenPoint(corners[0]), high = camera.WorldToScreenPoint(corners[2]);
            return new Rect(low, high - low);
        }

        [UnityTest]
        public IEnumerator NothingIsCutOffInAnyWindow()
        {
            string longText = string.Join(" ", Enumerable.Repeat("The service has a great deal to say about /Users/somebody/Library/Application Support/ImagineVR.", 6));
            var talkative = new Played();
            for (int i = 0; i < 4; i++) talkative.Is[i] = new Standing { State = "failed", Message = longText, Retry = true };
            yield return OpenAtHome(talkative);
            foreach (Vector2Int size in new[] { new Vector2Int(1280, 720), new Vector2Int(2560, 1440), new Vector2Int(960, 540), new Vector2Int(1720, 720), new Vector2Int(1440, 1080), new Vector2Int(700, 900) })
            {
                RenderTexture before = _host.Camera.targetTexture;
                _host.Camera.targetTexture = new RenderTexture(size.x, size.y, 24);
                if (before != null) Object.DestroyImmediate(before);
                yield return Frames(3);
                foreach (HostPage page in (HostPage[])Enum.GetValues(typeof(HostPage)))
                {
                    Screens.Go(page);
                    yield return Frames(2);
                    string where = page + " at " + size + ": ";
                    var window = new Rect(-0.5f, -0.5f, size.x + 1f, size.y + 1f);
                    var taken = new List<Rect>();
                    foreach (HostButton button in Screens.Order)
                    {
                        Rect at = On(_host.Camera, (RectTransform)button.transform);
                        Assert.IsTrue(window.Contains(at.min) && window.Contains(at.max), where + button.name + " is at " + at);
                        Assert.IsFalse(taken.Any(each => each.Overlaps(at)), where + button.name + " is on top of another");
                        taken.Add(at);
                    }
                    foreach (TextMeshProUGUI text in _host.GetComponentsInChildren<TextMeshProUGUI>())
                    {
                        text.ForceMeshUpdate();
                        Rect at = On(_host.Camera, text.rectTransform);
                        Assert.IsTrue(window.Contains(at.min) && window.Contains(at.max), where + text.text + " is at " + at);
                        if (text.name != "Message") Assert.IsFalse(text.isTextTruncated, where + "not all of it is there: " + text.text);
                        else Assert.AreEqual(4, text.textInfo.lineCount, where + "a long message is four lines, and dots");
                    }
                }
                Screens.Go(HostPage.Home);
            }
        }
    }
}
