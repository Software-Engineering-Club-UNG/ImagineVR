using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Setting up the AI key and speech in the Mac app (#276), as somebody does it, against a service and a Keychain that the test plays. The Keychain
    /// of whoever runs this is not touched, and nothing here can be paid for.
    /// </summary>
    public sealed class SetupTests : OnHost
    {
        const string Test = "sk-or-test", Other = "sk-or-b-test";

        /// <summary>A Keychain that does as the test says, and notes what it was asked.</summary>
        public sealed class PlayedKeys : IKeyStore
        {
            public volatile string In;
            public KeyAnswer? Says;
            public readonly ManualResetEventSlim Answers = new ManualResetEventSlim(true);
            public readonly List<string> Asked = new List<string>();
            public bool OnMain;
            readonly int _main = Thread.CurrentThread.ManagedThreadId;

            KeyAnswer Did(string what, Func<KeyAnswer> does)
            {
                if (Thread.CurrentThread.ManagedThreadId == _main) OnMain = true;
                Answers.Wait(10000);
                lock (Asked) Asked.Add(what);
                return Says ?? does();
            }

            public KeyAnswer Read(out string key)
            {
                string found = null;
                KeyAnswer answer = Did("read", () => { found = In; return found != null ? KeyAnswer.Done : KeyAnswer.NotThere; });
                key = found;
                return answer;
            }

            public KeyAnswer Keep(string key) => Did("keep", () => { In = key; return KeyAnswer.Done; });
            public KeyAnswer Forget() => Did("forget", () => { bool there = In != null; In = null; return there ? KeyAnswer.Done : KeyAnswer.NotThere; });
        }

        PlayedService _played;
        PlayedKeys _keychain;
        readonly List<string> _log = new List<string>();

        [SetUp]
        public void Play()
        {
            _keychain = new PlayedKeys();
            _played = new PlayedService { Keys = _keychain };
            HostApp.Made = _played.Service;
            _log.Clear();
            Application.logMessageReceivedThreaded += Note;
        }

        [TearDown]
        public void Stop()
        {
            Application.logMessageReceivedThreaded -= Note;
            _keychain.Answers.Set();
            Close();
            _played.Dispose();
        }

        void Note(string message, string stack, LogType type) { lock (_log) _log.Add(message + stack); }

        HostService Service => _host.Service;
        int Posted(string path) => _played.Http.To(path).Count(r => r.Method == "POST");
        /// <summary>So often and not more: it is on its way for some frames after a button was pressed.</summary>
        IEnumerator Asked(int times, string path)
        {
            yield return Until(() => Posted(path) >= times, "never asked " + times + " times: " + path);
            Assert.AreEqual(times, Posted(path));
        }
        HostField Field => Screens.Order.OfType<HostField>().Single();

        IEnumerator At(HostPage page)
        {
            yield return OpenAtHome();
            yield return Until(() => Service.Of(Part.Provider).State != null && Service.Key != KeyPlace.Reading, "it is up");
            Screens.Go(page);
            yield return Frames(2);
        }

        /// <summary>By the keyboard alone, and it is seen where that is.</summary>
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

        IEnumerator PasteKey(string key)
        {
            _copied = key;
            if (Screens.Focus != Field) Screens.Select(Field);
            yield return Frames(1);
            yield return Press(Key.LeftMeta, Key.V);
        }

        /// <summary>It is in nothing that can be seen, read out of a picture, or found in a file or a log.</summary>
        void Nowhere(string key)
        {
            foreach (TMP_Text text in _host.GetComponentsInChildren<TMP_Text>(true))
                for (int i = 3; i + 4 <= key.Length; i++) StringAssert.DoesNotContain(key.Substring(i, 4), text.text);
            if (Directory.Exists(_data)) foreach (string file in Directory.GetFiles(_data, "*", SearchOption.AllDirectories)) StringAssert.DoesNotContain(key, File.ReadAllText(file));
            lock (_log) Assert.IsFalse(_log.Any(line => line.Contains(key)));
            Assert.IsFalse(_played.Runs.Any(run => run.Line.Contains(key)));
        }

        // ------------------------------------------------------------------ the key

        [UnityTest]
        public IEnumerator WhatGoesWhereIsSaidBeforeAKeyIsAskedForAndNothingIsAskedByItself()
        {
            yield return OpenAtHome();
            yield return UntilRead("AI provider.*Needs setup");
            yield return Choose("AI provider button");
            Assert.AreEqual(HostPage.Builder, Screens.Page);
            foreach (string said in new[] { "The sound isn't sent anywhere", "OpenRouter and the maker of the model", "Setting it up is free", "There is no key yet" }) StringAssert.Contains(said, Read());
            Assert.AreSame(Field, Screens.Focus, "it can be pasted at once");
            string opened = null;
            Screens.Open = address => opened = address;
            yield return Choose("Get a key in the browser");
            Assert.AreEqual("https://openrouter.ai/keys", opened);
            for (int i = 0; i < 40; i++) { _time += 1.0; yield return null; }
            Assert.IsFalse(_played.Http.All.Any(r => r.Method == "POST"), "nothing is asked for but how things are");
        }

        [UnityTest]
        public IEnumerator AKeyIsMaskedHandedOverOnceAndShownNowhere([Values(false, true)] bool remember)
        {
            yield return At(HostPage.Builder);
            yield return PasteKey("  " + Test + "\n");
            StringAssert.Contains("••••••••••", Read());
            Nowhere(Test);
            yield return Choose(remember ? "Remember on this Mac" : "Use for this session");
            yield return UntilRead(remember ? "There is a key, and it is remembered on this Mac" : "There is a key. It is used until ImagineVR is closed");
            CollectionAssert.AreEqual(new[] { Test }, _played.Given);
            Assert.AreEqual(remember ? Test : null, _keychain.In);
            Nowhere(Test);
            StringAssert.DoesNotContain("Ready to build", Read());
            Assert.AreEqual(0, Posted("/control/key/check"), "it is not checked by itself");
            CollectionAssert.IsSubsetOf(new[] { "Check the key", "Replace", "Forget" }, Screens.Order.Select(b => b.name));
            Assert.IsEmpty(Screens.Order.OfType<HostField>());

            // each service that comes after it is given it as well, and asked nothing more
            _played.Last.Ended = 1;
            yield return Until(() => _played.Given.Count == 2, "it is given again");
            CollectionAssert.AreEqual(new[] { Test, Test }, _played.Given);
            yield return OpenAtHome();
            yield return Until(() => Service.Runs && Service.Key != KeyPlace.Reading && Service.Of(Part.Provider).State != null, "up again");
            Assert.AreEqual(remember ? 3 : 2, _played.Given.Count, "the app was closed and opened");
            Assert.AreEqual(remember ? KeyPlace.Keychain : KeyPlace.None, Service.Key);
            Assert.IsFalse(_keychain.OnMain, "the Keychain may ask somebody, and no frame waits for that");
            Nowhere(Test);
        }

        [UnityTest]
        public IEnumerator WhatIsNoKeyIsSaidAndTheOneThatIsThereStays()
        {
            yield return At(HostPage.Builder);
            Screens.Select(Button("Use for this session"));
            yield return Frames(2);
            InputSystem.QueueTextEvent(_keys, ' ');
            yield return Press(Key.Space);
            StringAssert.Contains("Paste a key first.", Read());
            Assert.AreSame(Field, Screens.Focus);
            Assert.IsTrue(Field.Empty, "the Space that led there isn't written in it");
            yield return PasteKey("short");
            yield return Choose("Remember on this Mac");
            yield return UntilRead("That doesn't look like a key");
            Assert.IsNull(_keychain.In);
            Assert.AreSame(Field, Screens.Focus);
            Assert.IsTrue(Field.Empty);

            yield return PasteKey(Test);
            yield return Choose("Remember on this Mac");
            yield return UntilRead("is remembered on this Mac");
            Screens.Select(Button("Replace"));
            yield return Frames(1);
            InputSystem.QueueTextEvent(_keys, ' ');
            yield return Press(Key.Space);
            Assert.AreSame(Field, Screens.Focus);
            Assert.IsTrue(Field.Empty, "the Space that opened it isn't written in it");
            yield return PasteKey("short");
            yield return Choose("Use for this session");
            yield return UntilRead("That doesn't look like a key");
            Assert.AreEqual(KeyPlace.Keychain, Service.Key);
            Assert.AreEqual(Test, _keychain.In);

            // another for this session, with the first still kept, and then in its place
            yield return PasteKey(Other);
            yield return Choose("Use for this session");
            yield return UntilRead("used until ImagineVR is closed.*Another key is still remembered on this Mac");
            Assert.AreEqual(Test, _keychain.In);
            yield return Choose("Replace");
            yield return PasteKey(Other);
            yield return Choose("Remember on this Mac");
            yield return UntilRead("is remembered on this Mac");
            Assert.AreEqual(Other, _keychain.In);
            CollectionAssert.AreEqual(new[] { Test, Other, Other }, _played.Given);
        }

        [UnityTest]
        public IEnumerator WhenTheKeychainIsNotToBeHadThatIsSaidAndNothingElseIsWritten()
        {
            foreach (var each in new[] { (KeyAnswer.Locked, "Keychain is locked"), (KeyAnswer.Refused, "didn't let ImagineVR in") })
            {
                _keychain.Says = null;
                yield return At(HostPage.Builder);
                _keychain.Says = each.Item1;
                yield return PasteKey(Test);
                yield return Choose("Remember on this Mac");
                yield return UntilRead(each.Item2 + ".*used until ImagineVR is closed, and is kept nowhere");
                Assert.AreEqual(KeyPlace.Session, Service.Key, "it is in use all the same");
                Assert.IsNull(_keychain.In);
                Nowhere(Test);

                // the next time it can't be read either, until somebody has unlocked it
                yield return At(HostPage.Builder);
                StringAssert.Contains(each.Item2, Read());
                Assert.IsTrue(Screens.Order.Any(b => b.name == "Remember on this Mac"));
                _keychain.Says = null;
                _keychain.In = Other;
                yield return Choose("Ask the Keychain again");
                yield return UntilRead("There is a key, and it is remembered");
                Assert.AreEqual(Other, _played.Given.Last());
                _keychain.In = null;
            }
            _keychain.Says = KeyAnswer.Unavailable;
            yield return At(HostPage.Builder);
            StringAssert.Contains("can't be used here. A key can't be remembered", Read());
            CollectionAssert.DoesNotContain(Screens.Order.Select(b => b.name), "Remember on this Mac");
            yield return PasteKey(Test);
            yield return Choose("Use for this session");
            yield return UntilRead("There is a key. It is used until");
            Nowhere(Test);
        }

        [UnityTest]
        public IEnumerator AForgottenKeyIsOutOfUseFirstAndIsNotUsedAgainEvenIfItCouldNotBeRemoved()
        {
            _keychain.In = Test;
            yield return At(HostPage.Builder);
            StringAssert.Contains("There is a key, and it is remembered on this Mac", Read());
            yield return Choose("Forget");
            StringAssert.Contains("OpenRouter doesn't show a key twice", Read());
            yield return Choose("Keep it");
            Assert.AreEqual(0, Posted("/control/key/forget"));

            // the Keychain is locked: it is out of use, and that it is still there is said
            _keychain.Says = KeyAnswer.Locked;
            int after = -1;
            var forget = _played.Answers["POST /control/key/forget"];
            _played.Answers["POST /control/key/forget"] = r => { lock (_keychain.Asked) after = _keychain.Asked.Count(each => each == "forget"); return forget(r); };
            yield return Choose("Forget");
            yield return Choose("Forget it");
            yield return UntilRead("out of use, but it is still kept.*locked");
            Assert.AreEqual(0, after, "the service was told first");
            Assert.AreEqual(KeyPlace.None, Service.Key);
            _keychain.Says = null;
            int given = _played.Given.Count;
            _played.Last.Ended = 1;
            yield return Until(() => _played.Runs.Count == 2 && Service.Of(Part.Provider).State != null, "another service");
            for (int i = 0; i < 20; i++) { _time += 0.5; yield return null; }
            Assert.AreEqual(given, _played.Given.Count, "it isn't given to the next one");

            // one that still has it is told again
            _played.Now(() => _played.Builds("set", "unknown", "not_asked", ""));
            int told = Posted("/control/key/forget");
            yield return Until(() => Posted("/control/key/forget") > told, "told again");

            // and this time it goes
            Screens.Go(HostPage.Home);
            Screens.Go(HostPage.Builder);
            yield return PasteKey(Test);
            yield return Choose("Remember on this Mac");
            yield return UntilRead("There is a key, and it is remembered");
            told = Posted("/control/key/forget");
            yield return Choose("Forget");
            yield return Choose("Forget it");
            yield return UntilRead("There is no key yet.*The key is forgotten");
            Assert.IsNull(_keychain.In);
            Assert.AreEqual(told + 1, Posted("/control/key/forget"));
        }

        [UnityTest]
        public IEnumerator CheckingSaysWhatTheServiceSaysAndWhoseBudgetItIs()
        {
            _keychain.In = Test;
            yield return At(HostPage.Builder);
            void Answers(string result, string message, string budget) => _played.Answers["POST /control/key/check"] = _ =>
                (200, "{\"result\":\"" + result + "\",\"message\":\"" + message + "\",\"budget\":" + budget + ",\"generation\":" + _played.Builds("set", result == "accepted" ? "unknown" : "not_ready", result == "accepted" ? "key_accepted" : result, message) + "}");
            var all = new[]
            {
                ("accepted", "Key accepted, model selected.", "{\"limit\":20,\"left\":12.5,\"resets\":\"monthly\"}", "This key may still spend $12.50 this month, of a limit of $20.00."),
                ("accepted", "Key accepted, model selected.", "{\"limit\":null,\"left\":null,\"resets\":null}", "This key has no limit of its own. What is left on your account isn't known here."),
                ("key_rejected", "The AI provider doesn't accept the key.", "null", ""),
                ("out_of_credit", "The AI account has no credit left.", "{\"limit\":5,\"left\":0,\"resets\":null}", "This key may still spend $0.00, of a limit of $5.00."),
                ("no_network", "The AI can't be reached.", "null", "")
            };
            int pressed = 0;
            foreach ((string result, string message, string budget, string words) in all)
            {
                Answers(result, message, budget);
                yield return Choose("Check the key");
                yield return UntilRead(System.Text.RegularExpressions.Regex.Escape(message) + ".*" + System.Text.RegularExpressions.Regex.Escape(words));
                Assert.AreEqual(++pressed, Posted("/control/key/check"));
                StringAssert.DoesNotContain("Ready to build", Read());
                if (budget == "null") StringAssert.DoesNotContain("spend $", Read());
                Assert.AreEqual(result == "key_rejected", Button("Replace").Leads, "another check of the same key is no help");
                Assert.AreEqual(result == "out_of_credit" || result == "no_network", Button("Check the key").Leads);
            }
            Screens.Go(HostPage.Home);
            yield return UntilRead("The AI can't be reached");
            for (int i = 0; i < 30; i++) { _time += 1.0; yield return null; }
            Assert.AreEqual(pressed, Posted("/control/key/check"));

            // what a request found out is there as well, for somebody who comes to it from Home
            _played.Now(() => _played.Builds("set", "not_ready", "key_rejected", "The AI provider doesn't accept the key."));
            yield return UntilRead("Needs setup.*doesn't accept the key");
            yield return Choose("AI provider button");
            StringAssert.Contains("The AI provider doesn't accept the key.", Read());
            Assert.AreEqual("Replace", Screens.Focus.name);
            Screens.Go(HostPage.Home);

            // it falls over while it is asked: that is said, and it is not asked again
            _played.Answers["POST /control/key/check"] = _ => null;
            Screens.Go(HostPage.Builder);
            yield return Choose("Check the key");
            yield return Until(() => Posted("/control/key/check") == pressed + 1, "it is asked");
            _played.Last.Ended = 1;
            yield return UntilRead("The service didn't answer");
            yield return Until(() => Service.Key == KeyPlace.Keychain, "up again");
            for (int i = 0; i < 20; i++) { _time += 0.5; yield return null; }
            Assert.AreEqual(pressed + 1, Posted("/control/key/check"));
        }

        [UnityTest]
        public IEnumerator AKeychainThatAsksSomebodyHoldsUpNothing()
        {
            _keychain.In = Test;
            _keychain.Answers.Reset();
            yield return OpenAtHome();
            yield return UntilRead("AI provider.*Checking.*Waiting for this Mac's Keychain");
            Screens.Go(HostPage.Builder);
            yield return Frames(2);
            StringAssert.Contains("It may be asking you something", Read());
            yield return Press(Key.Escape);
            yield return Press(Key.Enter);
            Assert.AreEqual(HostPage.Hosting, Screens.Page, "everything else goes on");
            Assert.IsEmpty(_played.Given);
            _keychain.Answers.Set();
            yield return Until(() => Service.Key == KeyPlace.Keychain, "it is given then");
        }

        // ------------------------------------------------------------------ typing

        [UnityTest]
        public IEnumerator InALineTheKeysAreForWriting()
        {
            yield return At(HostPage.Builder);
            HostField field = Field;
            yield return Type("ab");
            InputSystem.QueueTextEvent(_keys, ' ');     // a Space is a letter and a key at once
            yield return Press(Key.Space);
            yield return Type("c\r\t\uF702");
            Assert.AreEqual("ab c", field.Text, "and what a Mac sends for the arrows is no letter");
            Assert.AreSame(field, Screens.Focus);
            Assert.AreEqual(0, Posted("/control/key"));
            yield return Press(Key.LeftArrow);
            yield return Press(Key.RightArrow);
            Assert.AreSame(field, Screens.Focus);

            yield return Press(Key.Backspace);
            Assert.AreEqual("ab ", field.Text);
            yield return Type("defgh");
            yield return Hold(Key.Backspace);
            for (int i = 0; i < 4; i++) { _time += 0.1; yield return null; }
            Assert.AreEqual("ab defg", field.Text, "it is held, and waits a little");
            for (int i = 0; i < 4; i++) { _time += 0.1; yield return null; }
            Assert.Less(field.Text.Length, 6, "and then goes on");
            yield return Hold();

            InputSystem.QueueTextEvent(_keys, 'x');     // with Cmd it is an order, and no letter
            yield return Press(Key.LeftMeta, Key.X);
            StringAssert.DoesNotContain("x", field.Text);
            yield return Press(Key.LeftMeta, Key.A);
            yield return Type("new");
            Assert.AreEqual("new", field.Text);
            _copied = "one\ntwo";
            yield return Press(Key.RightMeta, Key.V);
            Assert.AreEqual("one two", field.Text, "a key goes in place of what was there");
            _copied = new string('k', 1000);
            yield return Press(Key.LeftMeta, Key.V);
            Assert.AreEqual(HostField.Longest, field.Text.Length);
            yield return Frames(1);
            Whole("a long key: ");

            // Esc takes away what was typed, and then goes back; Enter leads to what is to be done with it
            yield return Press(Key.Escape);
            Assert.AreEqual(HostPage.Builder, Screens.Page);
            Assert.IsTrue(field.Empty);
            yield return Type("something");
            yield return Press(Key.Enter);
            Assert.AreEqual("Remember on this Mac", Screens.Focus.name);
            Assert.AreEqual(0, Posted("/control/key"), "one Enter keeps nothing");
            yield return Type("lost");
            Assert.AreEqual("something", field.Text, "letters are for what has the focus");
            yield return Press(Key.UpArrow);
            yield return Press(Key.UpArrow);
            Assert.AreSame(field, Screens.Focus);
            yield return Press(Key.DownArrow);
            Assert.AreNotSame(field, Screens.Focus);
            Screens.Select(field);
            yield return Press(Key.Escape);
            yield return Press(Key.Escape);
            Assert.AreEqual(HostPage.Home, Screens.Page);
            Screens.Go(HostPage.Builder);
            Assert.IsTrue(Field.Empty);
            field = Field;
            yield return Frames(2);
            yield return Type("abc");
            Assert.AreEqual("abc", field.Text);
            Screens.Go(HostPage.Home);
            Assert.IsTrue(field.Empty, "nothing waits there for the next one to come by");
            Screens.Go(HostPage.Builder);

            // with the mouse alone
            _copied = Test;
            yield return Mouse(Button("Paste"), true);
            yield return Mouse(Button("Paste"), false);
            Assert.AreEqual(Test, Field.Text);
            yield return Mouse(Button("Use for this session"), true);
            yield return Mouse(Button("Use for this session"), false);
            yield return UntilRead("There is a key");
        }

        // ------------------------------------------------------------------ speech

        void Speech(string state, string code = null, string message = null, string copy = null) => _played.Now(() =>
        {
            _played.Speech["state"] = state;
            _played.Speech["code"] = code;
            _played.Speech["message"] = message;
            _played.Speech["copy"] = copy;
            _played.Status["state"] = state == "ready" ? "ready" : state == "loading" ? "loading_speech" : "degraded";
        });

        void Coming(string state, double done = 0, string code = null, string message = null, double lacking = 0) => _played.Now(() =>
        {
            _played.Download["state"] = state;
            _played.Download["done"] = done;
            _played.Download["code"] = code;
            _played.Download["message"] = message;
            _played.Download["lacking"] = lacking;
        });

        [UnityTest]
        public IEnumerator SpeechIsFetchedOnlyWhenSomebodySaysSoAndCanBeStoppedAndGoneOnWith()
        {
            Speech("missing", "no_weights", "The files for speech recognition are not on this computer yet.");
            foreach (string what in new[] { "download", "cancel", "check" })
                _played.Answers["POST /control/speech/" + what] = _ =>
                {
                    if (what == "download") _played.Download["state"] = "running";
                    if (what == "cancel") { _played.Download["state"] = "none"; _played.Download["done"] = 0.0; }
                    return (200, MiniJson.Serialize(_played.Speech));
                };
            yield return OpenAtHome();
            yield return UntilRead("Speech.*Needs setup.*not on this computer yet");
            yield return Choose("Speech button");
            Assert.AreEqual(HostPage.Speech, Screens.Page);
            foreach (string said in new[] { "148 MB", "huggingface.co", "MIT", "address on the internet", "Nothing is fetched until you say so", "The sound isn't sent anywhere", "can be typed" }) StringAssert.Contains(said, Read());
            for (int i = 0; i < 30; i++) { _time += 1.0; yield return null; }
            Assert.IsFalse(_played.Http.All.Any(r => r.Method == "POST"));

            Assert.AreEqual("Download", Screens.Focus.name);
            yield return Press(Key.Enter);
            yield return Asked(1, "/control/speech/download");
            Coming("running", 73e6);
            yield return UntilRead("Fetching the files for speech.*73 of 148 MB");
            CollectionAssert.AreEqual(new[] { "Cancel", "Back" }, Screens.Order.Select(b => b.name));
            yield return Press(Key.Escape);
            yield return UntilRead("Speech.*Downloading.*73 of 148 MB");
            Screens.Go(HostPage.Speech);
            yield return Choose("Cancel");
            yield return UntilRead("Nothing is fetched until you say so");
            yield return Asked(1, "/control/speech/cancel");

            // it broke off: it goes on from there, or what came is removed
            Coming("failed", 90e6, "source_down", "The download of the speech recognition files broke off. Try again to go on from there.");
            yield return UntilRead("90 of 148 MB are here already.*broke off");
            Assert.AreEqual("Go on", ((HostButton)Button("Download")).Label.text);
            CollectionAssert.AreEqual(new[] { "Download", "Remove what came", "Back" }, Screens.Order.Select(b => b.name));
            yield return Choose("Remove what came");
            yield return Asked(2, "/control/speech/cancel");
            Coming("none", 20e6);
            yield return UntilRead("20 of 148 MB are here already");
            yield return Choose("Download");
            yield return Asked(2, "/control/speech/download");
            Coming("checking", 147769510);
            yield return UntilRead("All of it is here, and is being tried out");
            CollectionAssert.AreEqual(new[] { "Back" }, Screens.Order.Select(b => b.name), "it can't be stopped now");
            Coming("none");
            Speech("ready", copy: "app");
            yield return UntilRead("Ready. What is said in the headset is understood on this Mac");
            CollectionAssert.DoesNotContain(Screens.Order.Select(b => b.name), "Download");
        }

        [UnityTest]
        public IEnumerator WhatIsWrongWithSpeechIsSaidWithWhatHelps()
        {
            yield return At(HostPage.Speech);
            Speech("missing", "no_weights", "Not here yet.");
            Coming("none", lacking: 120e6);
            yield return UntilRead("120 MB more have to be free");
            CollectionAssert.AreEqual(new[] { "Back" }, Screens.Order.Select(b => b.name), "there is no point in trying");
            StringAssert.Contains("Nothing is fetched until", Read());
            Coming("none");
            yield return Until(() => Screens.Order.Any(b => b.name == "Download"), "there is room now");
            Assert.AreEqual("Back", Screens.Focus.name, "an Enter that was meant for one thing doesn't do another");
            Screens.Select(Button("Download"));

            _played.Answers["POST /control/speech/download"] = _ => (409, "{\"code\":\"no_space\",\"message\":\"There isn't enough room on the disk for the speech recognition files.\",\"lacking\":5}");
            yield return Press(Key.Enter);
            yield return UntilRead("There isn't enough room on the disk");

            Speech("missing", "damaged", "The files are damaged. Download them again.");
            yield return UntilRead("The files are damaged");
            Assert.IsTrue(Screens.Order.Any(b => b.name == "Download"));
            Speech("failed", "library", "A part is missing. Install ImagineVR again.");
            yield return UntilRead("Install ImagineVR again");
            CollectionAssert.AreEqual(new[] { "Back" }, Screens.Order.Select(b => b.name));
            foreach (string code in new[] { "load_failed", "not_heard" })
            {
                Speech("failed", code, "It can't be started: " + code);
                yield return UntilRead("It can't be started: " + code);
                Assert.IsFalse(Screens.Order.Any(b => b.name == "Download"), "another download is no help");
                int before = Posted("/control/speech/check");
                _played.Answers["POST /control/speech/check"] = _ => (200, MiniJson.Serialize(_played.Speech));
                yield return Choose("Try again");
                yield return Asked(before + 1, "/control/speech/check");
            }
            Speech("ready", copy: "shared");
            yield return UntilRead("another program had fetched, and only reads them");
            Speech("loading");
            yield return UntilRead("Getting ready. Typing works already");
        }

        // ------------------------------------------------------------------ and without any of it

        [UnityTest]
        public IEnumerator WithoutAServiceAKeyOrSpeechEverythingElseIsWithinReach()
        {
            _played.Listens = false;
            Speech("missing", "no_weights", "Not here yet.");
            yield return OpenAtHome();
            foreach (HostPage page in new[] { HostPage.Hosting, HostPage.Help, HostPage.Settings, HostPage.Builder, HostPage.Speech, HostPage.Choices, HostPage.Models, HostPage.Spending })
            {
                Screens.Go(page);
                yield return Frames(2);
                Assert.IsTrue(Screens.Focus.Marked, page.ToString());
                if (page >= HostPage.Builder) StringAssert.Contains("The service has to run first", Read());
                yield return Press(Key.Escape);
                Assert.AreEqual(HostPage.Home, Screens.Page);
            }
            _played.Last.Said = _played.Listening(_played.Last);
            yield return UntilRead("Speech.*Needs setup.*AI provider.*Needs setup");
            Screens.Go(HostPage.Settings);
            yield return UntilRead("Who builds.*There is no key yet.*Speech.*Its files are not here yet");
            Screens.Go(HostPage.Builder);
            Screens.Go(HostPage.Speech);
            yield return Press(Key.Escape);
            Assert.AreEqual(HostPage.Builder, Screens.Page, "back is where they came from");
            yield return Press(Key.Escape);
            Assert.AreEqual(HostPage.Settings, Screens.Page);
        }

        [UnityTest]
        public IEnumerator NothingOfTheSetupIsCutOffWithTheLongestThatItMaySay()
        {
            string message = "The AI account has no credit left, or its key has reached its limit. Add credit or raise the limit at openrouter.ai, then ask again. Nothing was charged for finding that out.";
            _keychain.In = Test;
            _played.Answers["GET /control/settings"] = _ => (200, "{\"revision\":1,\"by\":\"openrouter\",\"preset\":\"balanced\",\"ceiling\":null,\"models\":{\"builder\":{\"id\":\"some-maker/a-model-with-a-remarkably-long-name-2026-preview\",\"name\":null,\"price\":{\"in\":0.1,\"out\":12.5}}},\"problems\":[]}");
            _played.Answers["POST /control/key/check"] = _ => (200, "{\"result\":\"out_of_credit\",\"message\":\"" + message + "\",\"budget\":{\"limit\":1000,\"left\":0,\"resets\":\"monthly\"},\"generation\":" + _played.Builds("set", "not_ready", "out_of_credit", message) + "}");
            Speech("missing", "damaged", "The files for speech recognition on this computer are damaged or not all there. Download them again.");
            yield return At(HostPage.Builder);
            yield return UntilRead("a-remarkably-long-name");
            yield return Choose("Check the key");
            yield return UntilRead("Nothing was charged");
            foreach (var size in new[] { new Vector2Int(1280, 720), new Vector2Int(960, 540), new Vector2Int(1440, 1080) })
            {
                RenderTexture before = _host.Camera.targetTexture;
                _host.Camera.targetTexture = new RenderTexture(size.x, size.y, 24);
                if (before != null) UnityEngine.Object.DestroyImmediate(before);
                yield return Frames(3);
                Whole("checked, at " + size + ": ");
            }
            yield return Choose("Forget");
            Whole("really: ");
            yield return Choose("Keep it");
            _keychain.Says = KeyAnswer.Locked;
            yield return Choose("Replace");
            yield return PasteKey(Other);
            Whole("replacing: ");
            yield return Choose("Remember on this Mac");
            yield return UntilRead("kept nowhere");
            Whole("not kept: ");
            yield return At(HostPage.Builder);
            Whole("locked: ");
            yield return PasteKey("short");
            yield return Choose("Use for this session");
            yield return UntilRead("doesn't look like");
            Whole("locked, and no key: ");

            Screens.Go(HostPage.Speech);
            Coming("failed", 90e6, "source_down", "The download of the speech recognition files broke off. Try again to go on from there.");
            yield return UntilRead("broke off");
            Whole("broken off: ");
            Coming("none", 90e6, lacking: 58e6);
            yield return UntilRead("have to be free");
            Whole("no room: ");
            Coming("running", 90e6);
            yield return UntilRead("Fetching");
            Whole("fetching: ");
        }
    }
}
