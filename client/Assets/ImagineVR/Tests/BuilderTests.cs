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
    /// Who builds, in the Mac app (#325): OpenRouter or the Claude that somebody uses already, chosen, let in, told to begin and sent away as somebody does it.
    /// What the service says of Claude is out of shared/desktop-claude.json, which the service is held to as well. No Claude is asked anything.
    /// </summary>
    public sealed class BuilderTests : OnHost
    {
        PlayedService _played;
        SetupTests.PlayedKeys _keychain;
        Dictionary<string, object> _states;
        string _by, _state;
        bool _movable, _bundled;
        (int, string)? _no;
        readonly List<string> _opened = new List<string>(), _copies = new List<string>();

        [SetUp]
        public void Play()
        {
            _states = Hosted.Shared("desktop-claude").Under("states");
            (_by, _state, _movable, _bundled, _no) = ("openrouter", "off", false, true, null);
            _opened.Clear();
            _copies.Clear();
            _played = new PlayedService { Keys = _keychain = new SetupTests.PlayedKeys() };
            _played.Answers["GET /control/settings"] = _ => (200, Settings());
            _played.Answers["POST /control/settings"] = request =>
            {
                if (_no != null) return _no;
                _by = MiniJson.ParseObject(request.Body).Text("by") ?? _by;
                if (_by == "openrouter") _state = "off";
                Status();
                return (200, Settings());
            };
            _played.Answers["GET /control/claude"] = _ => (200, Claude());
            _played.Answers["POST /control/claude"] = request =>
            {
                if (_no != null) return _no;
                _state = MiniJson.ParseObject(request.Body).Yes("on") ? "waiting" : "off";
                Status();
                return (200, Claude());
            };
            _played.Answers["GET /control/spending"] = _ => (200, "{\"session\":{\"requests\":0,\"confirmed\":0,\"calculated\":0,\"estimated\":0,\"unpriced\":0},\"ceiling\":null,\"left\":null}");
            HostApp.Made = _played.Service;
        }

        [TearDown]
        public void Stop()
        {
            _keychain.Answers.Set();
            Close();
            _played.Dispose();
        }

        string Settings() => "{\"revision\":1,\"by\":\"" + _by + "\",\"preset\":\"balanced\",\"ceiling\":null,\"problems\":[],\"presets\":[],\"optional\":{},\"models\":{\"builder\":" +
            "{\"id\":\"a/b\",\"name\":\"Some Model\",\"chosen\":false,\"price\":{\"in\":0.1,\"out\":0.5},\"state\":\"offered\"}}}";

        string Claude()
        {
            string which = _by == "openrouter" ? "openrouter" : _movable ? "move_first" : !_bundled ? "from_source" : _state;
            var said = new Dictionary<string, object>(_states.Under(which).Under("claude")) { ["state"] = _state, ["on"] = _state != "off" };
            return MiniJson.Serialize(said);
        }

        /// <summary>The status goes by the same examples.</summary>
        void Status()
        {
            _played.Status["builder"] = _states.Under(_by == "openrouter" ? "openrouter" : _state).Under("builder");
            Dictionary<string, object> generation = _by == "claude" ? _states.Under(_state).Under("generation") : MiniJson.ParseObject("{\"by\":\"openrouter\",\"key\":\"none\",\"state\":\"not_ready\",\"why\":\"no_key\",\"message\":\"There is no key for the AI provider.\"}");
            foreach (string name in new[] { "by", "key", "state", "why", "message" }) _played.Building[name] = generation.Get(name);
        }

        /// <summary>It becomes so at Claude's end.</summary>
        void Becomes(string state) => _played.Now(() => { _state = state; Status(); });

        IEnumerator At(HostPage page, string by = "openrouter", string state = "off")
        {
            yield return OpenAtHome();
            Screens.Open = _opened.Add;
            Screens.Copy = _copies.Add;
            _played.Now(() => { (_by, _state) = (by, state); Status(); });
            _host.Service.ReadChoices();
            yield return Until(() => _host.Service.Choices.Text("by") == by && _host.Service.Building.Text("by") == by && _host.Service.ClaudeIs == state, "it is up");
            if (page != HostPage.Home) Screens.Go(page);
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

        string[] Posted => _played.Http.All.Where(each => each.Method == "POST").Select(each => each.Path + " " + each.Body).ToArray();

        [UnityTest]
        public IEnumerator ClaudeIsChosenLetInGivenTheToolsToldToBeginAndSentAway()
        {
            yield return At(HostPage.Builder);
            Assert.IsInstanceOf<HostField>(Screens.Focus, "a key can be pasted at once, as ever");
            StringAssert.Contains("OpenRouter and the maker of the model", Read());

            yield return Choose("Claude");
            yield return UntilRead("Claude is switched off, and nothing gets in");
            CollectionAssert.AreEqual(new[] { "/control/settings {\"by\":\"claude\",\"revision\":1}" }, Posted, "choosing it lets nobody in");
            foreach (string said in new[] { "The sound isn't sent anywhere", "OpenRouter is asked nothing", "your own Claude plan", "questions for permission" }) StringAssert.Contains(said, Read(), "before it is switched on");
            StringAssert.DoesNotContain("the maker of the model", Read());
            Assert.IsEmpty(Screens.Order.OfType<HostField>(), "there is no key to it");

            yield return Choose("Switch on");
            yield return UntilRead("1\\. Give Claude the tools.*2\\. Then say this.*Waiting for Claude");
            Assert.AreEqual("/control/claude {\"on\":true}", Posted.Last());
            Dictionary<string, object> at = _states.Under("waiting").Under("claude");
            Assert.AreSame(Button("Add to the Claude app"), Screens.Sheet(HostPage.Builder).First);
            yield return Choose("Add to the Claude app");
            CollectionAssert.AreEqual(new[] { "file:///Applications/ImagineVR%20Beta.app/Contents/Resources/ImagineVR.mcpb" }, _opened);
            StringAssert.Contains("in a window of its own", Read());
            yield return Choose("Copy the line for Claude Code");
            StringAssert.Contains("Paste it into Terminal", Read());
            Assert.AreSame(Button("Copy"), Screens.Sheet(HostPage.Builder).First, "the next thing to do");
            StringAssert.Contains(at.Text("say"), Read().Replace("\n", " "));
            yield return Choose("Copy");
            CollectionAssert.AreEqual(new[] { at.Text("line"), at.Text("say") }, _copies, "as they are");

            Becomes("connected");
            yield return UntilRead("Say this to it.*isn't waiting for wishes yet\\. Tell it to build");
            Assert.IsFalse(Screens.Order.Any(each => each.name == "Add to the Claude app"), "it has them");
            Becomes("listening");
            yield return UntilRead("Ready\\. Claude is waiting for wishes.*Keep that chat with Claude open");
            Becomes("building");
            yield return UntilRead("Claude is building");
            yield return Choose("Disconnect");
            yield return UntilRead("Claude is switched off");
            Assert.AreEqual("/control/claude {\"on\":false}", Posted.Last());

            yield return Choose("OpenRouter");
            yield return UntilRead("There is no key yet");
            Assert.AreEqual(1, Screens.Order.OfType<HostField>().Count());
            Assert.AreEqual(4, Posted.Length, "nothing else was asked for: " + string.Join("\n", Posted));
        }

        [UnityTest]
        public IEnumerator HomeAndTheSettingsSayWhoBuildsAndHowThatStands()
        {
            yield return At(HostPage.Home, "claude");
            yield return UntilRead("AI provider.*Switched off.*Claude is switched off\\.");
            yield return Choose("AI provider button");
            Assert.AreEqual(HostPage.Builder, Screens.Page);
            yield return Press(Key.Escape);
            foreach ((string state, string home, string settings) in new[]
            {
                ("waiting", "Waiting for Claude.*No Claude is connected yet\\.", "Claude\\. It isn't connected\\."), ("connected", "Tell Claude to build.*not waiting for wishes\\.", "Claude\\. It isn't waiting for wishes\\."),
                ("listening", "Ready to build.*Claude is listening\\.", "Claude\\. It is waiting for wishes\\."), ("building", "Ready to build.*Claude is building\\.", "Claude\\. It is building\\."), ("off", "Switched off", "Claude\\. It is switched off\\.")
            })
            {
                Becomes(state);
                yield return UntilRead("AI provider.*" + home);
                Assert.AreEqual(!home.StartsWith("Ready"), Screens.Order.Any(each => each.name == "AI provider button"), state);
                Screens.Go(HostPage.Settings);
                yield return UntilRead("Who builds.*" + settings + ".*For OpenRouter\\. Claude builds now.*Nothing is spent on OpenRouter while Claude builds");
                Whole("the settings, " + state + ": ");
                yield return Press(Key.Escape);
            }
            Screens.Go(HostPage.Spending);
            yield return UntilRead("Nothing is spent on OpenRouter\\. The limits of your own Claude plan apply.*Claude builds now, and spends nothing here");
            Whole("spending: ");
            yield return Press(Key.Escape);
            Screens.Go(HostPage.Choices);
            yield return UntilRead("Claude builds now\\. This is for OpenRouter\\..*OpenRouter builds with");
            Whole("choices: ");
            Assert.IsEmpty(Posted);
        }

        /// <summary>The Keychain may ask somebody something and wait for the answer. That is about a key, and Claude has none.</summary>
        [UnityTest]
        public IEnumerator TheKeychainIsNothingThatClaudeWaitsFor()
        {
            _keychain.Answers.Reset();
            yield return At(HostPage.Home, "claude", "listening");
            yield return UntilRead("AI provider.*Ready to build");
            Assert.AreEqual(KeyPlace.Reading, _host.Service.Key);
            Screens.Go(HostPage.Settings);
            yield return UntilRead("Claude\\. It is waiting for wishes");
            StringAssert.DoesNotContain("Keychain", Read());
        }

        [UnityTest]
        public IEnumerator FromSpeechItGoesOnToWhoBuildsAsLongAsThatIsNotSettled()
        {
            yield return At(HostPage.Speech, "claude", "waiting");
            yield return Choose("Set up who builds");
            Assert.AreEqual(HostPage.Builder, Screens.Page);
            yield return Press(Key.Escape);
            Becomes("listening");
            yield return Until(() => !Screens.Order.Any(each => each.name == "Set up who builds"), "nothing is left to set up");
        }

        /// <summary>A page that opens on a button which changes who builds would do so for whoever presses Enter once too often.</summary>
        [UnityTest]
        public IEnumerator WhoeverPressesEnterWithoutALookSendsNobodyAway([Values("listening", "building", "connected", "waiting")] string state)
        {
            yield return At(HostPage.Builder, "claude", state);
            yield return Until(() => _host.Service.Claude.Text("state") == state, "how it stands");
            yield return Frames(3);
            yield return Press(Key.Enter);
            yield return Frames(5);
            Assert.IsEmpty(Posted);
            Assert.AreEqual((state, "claude"), (_state, _by));
        }

        [UnityTest]
        public IEnumerator WhereItCannotBeThatIsSaidAndWhatToDo()
        {
            _movable = true;
            yield return At(HostPage.Builder, "claude");
            yield return UntilRead("Move ImagineVR to the Applications folder first");
            Assert.IsFalse(Screens.Order.Any(each => each.name == "Switch on"));
            _movable = false;
            yield return UntilRead("Claude is switched off");
            _no = (500, "{\"code\":\"cannot_write\",\"message\":\"ImagineVR can't write to its folder, so Claude stays switched off.\"}");
            yield return Choose("Switch on");
            yield return UntilRead("Claude is switched off.*can't write to its folder");
            Whole("cannot write: ");
            _no = (409, "{\"code\":\"refused\",\"message\":\"No.\",\"problems\":[{\"field\":\"revision\",\"code\":\"changed_since\",\"message\":\"Read them again.\"}]}");
            yield return Choose("OpenRouter");
            yield return UntilRead("Something was changed elsewhere meanwhile");
            Assert.IsTrue(_host.Service.ByClaude);

            // run from source there is no file for the Claude app, and nobody is offered one
            (_no, _bundled) = (null, false);
            yield return Choose("Switch on");
            yield return UntilRead("Waiting for Claude");
            Assert.IsFalse(Screens.Order.Any(each => each.name == "Add to the Claude app"));
            Assert.AreSame(Button("Copy the line for Claude Code"), Screens.Sheet(HostPage.Builder).First);
            Whole("from source: ");
        }

        [UnityTest]
        public IEnumerator NothingOfItIsCutOffInAnyWindow()
        {
            yield return At(HostPage.Builder, "claude");
            foreach (var size in new[] { new Vector2Int(1280, 720), new Vector2Int(960, 540), new Vector2Int(1440, 1080) })
            {
                RenderTexture before = _host.Camera.targetTexture;
                _host.Camera.targetTexture = new RenderTexture(size.x, size.y, 24);
                if (before != null) UnityEngine.Object.DestroyImmediate(before);
                foreach (string state in new[] { "off", "waiting", "connected", "listening", "building" })
                {
                    Becomes(state);
                    yield return Until(() => _host.Service.Claude.Text("state") == state, state);
                    yield return Frames(3);
                    Whole(state + " at " + size + ": ");
                    if (state != "waiting") continue;
                    yield return Choose("Copy the line for Claude Code");
                    yield return Frames(2);
                    Whole("copied, at " + size + ": ");
                }
            }
        }
    }
}
