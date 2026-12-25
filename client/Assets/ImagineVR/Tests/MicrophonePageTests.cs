using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Trying the microphone on the headset's panel (#186): in the lobby, and out of a Mac's world, where the Mac can be asked what it heard.</summary>
    public sealed class MicrophonePageTests
    {
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic;

        string _data, _dataBefore;
        IEar _earBefore;
        FakeEar _ear;
        GameObject _app;
        QuestLobby _lobby;
        Rig _rig;
        StandInMac _mac;
        Gamepad _pad;
        float _volume;
        bool _worn;
        InputSettings.EditorInputBehaviorInPlayMode _focus;
        InputSettings.BackgroundBehavior _behind;
        readonly List<InputAction> _actions = new List<InputAction>();

        [SetUp]
        public void SetUp()
        {
            Sfx.Init(null);
            (_dataBefore, _earBefore, _volume) = (ImagineApp.DataFolder, Ear.Here, AudioListener.volume);
            ImagineApp.DataFolder = _data = Path.Combine(Path.GetTempPath(), "imaginevr-microphone-tests-" + Guid.NewGuid().ToString("N"));
            ImagineApp.Quiet = true;
            AudioListener.volume = 0f;
            Ear.Here = _ear = new FakeEar();
            _pad = InputSystem.AddDevice<Gamepad>();
            (_focus, _behind) = (InputSystem.settings.editorInputBehaviorInPlayMode, InputSystem.settings.backgroundBehavior);
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        }

        [TearDown]
        public void TearDown()
        {
            if (_app != null) Object.DestroyImmediate(_app);
            _mac?.Dispose();
            _mac = null;
            foreach (InputAction action in _actions) action.Dispose();
            _actions.Clear();
            InputSystem.RemoveDevice(_pad);
            (InputSystem.settings.editorInputBehaviorInPlayMode, InputSystem.settings.backgroundBehavior) = (_focus, _behind);
            Library.ForgetMade();
            (ImagineApp.DataFolder, Ear.Here, AudioListener.volume) = (_dataBefore, _earBefore, _volume);
            ImagineApp.Quiet = false;
            if (Directory.Exists(_data)) Directory.Delete(_data, true);
        }

        FieldInfo Field(string name) => typeof(QuestLobby).GetField(name, Inst);
        T Of<T>(string field) => (T)Field(field).GetValue(_lobby);
        string Page => Field("_page").GetValue(_lobby).ToString();
        string Heading => Of<TextMeshProUGUI>("_heading").text;
        string Detail => Of<TextMeshProUGUI>("_detail").text;
        string[] Rows => Of<List<(string Label, Action Do)>>("_options").Select(each => each.Label).ToArray();
        SoundCheck Check => Of<SoundCheck>("_check");
        MacLink Link => Of<MacLink>("_link");
        bool Plays => _app.GetComponents<AudioSource>().Any(each => each.isPlaying);

        IEnumerator Opens()
        {
            _app = new GameObject("App");
            _lobby = _app.AddComponent<QuestLobby>();
            _rig = Of<Rig>("_rig");
            void Is(string field, InputActionType type, string control)
            {
                var action = new InputAction("Test" + field, type, "<Gamepad>/" + control);
                action.Enable();
                _actions.Add(action);
                typeof(Rig).GetField(field, Inst).SetValue(_rig, action);
            }
            Is("_stickR", InputActionType.Value, "rightStick");
            Is("_talk", InputActionType.Button, "buttonSouth");
            Is("_alt", InputActionType.Button, "buttonEast");
            Is("_menu", InputActionType.Button, "buttonWest");
            _rig.enabled = false;       // it would find that there is no headset
            typeof(Rig).GetField("<XrActive>k__BackingField", Inst).SetValue(_rig, true);
            _worn = true;
            Field("_head").SetValue(_lobby, (Func<(bool, bool)>)(() => (_worn, true)));
            yield return Frames(3);
        }

        static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        IEnumerator Until(Func<bool> done, string what)
        {
            for (float until = Time.realtimeSinceStartup + 10f; !done();)
            {
                Assert.Less(Time.realtimeSinceStartup, until, what + ". It says: " + Heading + " | " + Detail);
                yield return null;
            }
        }

        IEnumerator Down(params GamepadButton[] held)
        {
            var state = new GamepadState();
            foreach (GamepadButton each in held) state = state.WithButton(each);
            InputSystem.QueueStateEvent(_pad, state);
            yield return Frames(2);
        }

        IEnumerator Press(GamepadButton button) { yield return Down(button); yield return Down(); }

        /// <summary>Goes there with the stick, and chooses it.</summary>
        IEnumerator Chooses(string label)
        {
            CollectionAssert.Contains(Rows, label);
            for (int i = 0; Rows[Of<int>("_selected")] != label; i++)
            {
                Assert.Less(i, 12, "there is no way to " + label);
                InputSystem.QueueStateEvent(_pad, new GamepadState { rightStick = Vector2.down });
                yield return Frames(2);
                yield return Down();
            }
            yield return Press(GamepadButton.South);
        }

        IEnumerator Hears(float seconds, Func<float, float> sound)
        {
            for (float t = 0f; t < seconds - 0.001f; t += 0.1f)
            {
                float from = t;
                _ear.Hears(0.1f, s => sound(from + s));
                yield return null;
            }
            yield return null;
        }

        /// <summary>All of it can be read, above the meter and the choices. And a picture is left, to be looked at.</summary>
        void Seen(string name)
        {
            var heading = Of<TextMeshProUGUI>("_heading");
            var detail = Of<TextMeshProUGUI>("_detail");
            Assert.LessOrEqual(heading.GetPreferredValues(heading.text, 5000f, 0f).x, heading.rectTransform.rect.width, "more than one line: " + heading.text);
            float bottom = -detail.rectTransform.anchoredPosition.y + detail.GetPreferredValues(detail.text, detail.rectTransform.rect.width, 0f).y;
            var meter = Of<Box>("_meter");
            Assert.LessOrEqual(bottom, meter.gameObject.activeSelf ? -meter.rectTransform.anchoredPosition.y : 246f, "it runs into what is below: " + detail.text);
            Assert.LessOrEqual(Rows.Length, 8);
            QuestLobbyTests.Pictured(Of<RectTransform>("_panel"), "microphone-" + name);
        }

        void NothingIsLeft(string after)
        {
            Assert.IsFalse(_ear.IsOpen, "it still listens after " + after);
            Assert.IsFalse(Plays, "it is still heard after " + after);
            Assert.AreEqual(SoundCheck.Step.Closed, Check.Now, after);
            Assert.IsNull(Check.Wav(), "the sample is still there after " + after);
        }

        List<string> Files() => Directory.Exists(_data)
            ? Directory.GetFiles(_data, "*", SearchOption.AllDirectories).Where(each => !each.Contains("/logs/")).OrderBy(each => each).Select(each => each + " " + new FileInfo(each).Length).ToList()
            : new List<string>();

        [UnityTest]
        public IEnumerator InTheLobbyTheyHearThemselvesAndNothingIsKept()
        {
            yield return Opens();
            List<string> files = Files();
            yield return Chooses("Try the microphone");
            Assert.AreEqual(("Microphone", "Say something", true), (Page, Heading, _ear.IsOpen));
            CollectionAssert.AreEqual(new[] { "Listening…", "Back" }, Rows);
            Seen("1-say-something");
            // whoever holds A to speak, as in a world
            yield return Down(GamepadButton.South);
            yield return Hears(1f, FakeEar.Speech());
            Assert.AreEqual(("I can hear you", true), (Heading, Of<Box>("_level").gameObject.activeSelf));
            Seen("2-hears");
            yield return Hears(2.5f, FakeEar.Speech());
            yield return Down();
            Assert.AreEqual(("That was good", false, false), (Heading, _ear.IsOpen, Plays));
            CollectionAssert.AreEqual(new[] { "Play it back", "Try again", "Back" }, Rows, "without a Mac there is nobody to ask");
            Seen("3-good");
            yield return Press(GamepadButton.South);
            Assert.AreEqual((true, "This is how you sound", "Stop"), (Plays, Heading, Rows[0]));
            yield return Frames(10);
            Seen("4-plays");
            yield return Press(GamepadButton.South);
            Assert.AreEqual((false, "That was good"), (Plays, Heading));

            yield return Chooses("Try again");
            Assert.AreEqual(("Say something", true, 0), (Heading, _ear.IsOpen, Of<int>("_selected")));
            for (float until = Time.realtimeSinceStartup + 4.3f; Time.realtimeSinceStartup < until;) yield return null;
            Assert.AreEqual(("I hear nothing", true), (Heading, _ear.IsOpen));
            Seen("5-silence");
            yield return Hears(3.5f, t => FakeEar.Speech(2.5f)(t));
            Assert.AreEqual("Too loud", Heading);
            Seen("6-too-loud");
            yield return Press(GamepadButton.East);
            Assert.AreEqual("Home", Page);
            NothingIsLeft("leaving it");

            _ear.Allowed = false;
            yield return Chooses("Try the microphone");
            Assert.AreEqual(("Not allowed to listen", 1), (Heading, _ear.Asked));
            CollectionAssert.AreEqual(new[] { "Back" }, Rows);
            Seen("7-not-allowed");
            // they are asked by the headset, which takes the app its focus
            _app.SendMessage("OnApplicationFocus", false);
            _ear.Allowed = true;
            _app.SendMessage("OnApplicationFocus", true);
            yield return Frames(2);
            Assert.AreEqual(("Say something", 1), (Heading, _ear.Asked));
            yield return Press(GamepadButton.East);
            _ear.There = false;
            yield return Chooses("Try the microphone");
            Assert.AreEqual("No microphone", Heading);
            Seen("8-none");
            CollectionAssert.AreEqual(files, Files(), "something was written");
        }

        [UnityTest]
        public IEnumerator PutAwayOrTakenOffNothingIsLeftAndItBeginsAnew([Values("the headset is off", "another app", "asleep")] string away, [Values(false, true)] bool plays)
        {
            yield return Opens();
            yield return Chooses("Try the microphone");
            yield return Hears(plays ? 3.5f : 1f, FakeEar.Speech());
            if (plays) yield return Press(GamepadButton.South);
            Assert.AreEqual(plays, Plays);
            Assert.AreEqual(!plays, _ear.IsOpen);
            void Goes(bool gone)
            {
                if (away == "asleep") _app.SendMessage("OnApplicationPause", gone);
                else if (away == "another app") _app.SendMessage("OnApplicationFocus", !gone);
                else _worn = !gone;
            }
            Goes(true);
            if (away == "the headset is off") yield return null;        // the others may be the last that is heard of it
            NothingIsLeft(away);
            yield return Frames(5);
            NothingIsLeft(away);
            Goes(false);
            yield return Frames(2);
            Assert.AreEqual(("Microphone", "Say something", true), (Page, Heading, _ear.IsOpen));
        }

        /// <summary>In the world of a Mac that knows how, or doesn't.</summary>
        IEnumerator InAWorld(bool can, byte[] world = null)
        {
            yield return Opens();
            _mac = new StandInMac { Can = can ? new List<object> { "check-v1" } : null };
            if (world != null) _mac.World = world;
            Link.Dispose();
            HostedPlay play = Of<HostedPlay>("_play");
            var link = new MacLink(HeadsetSelf.Here("ABCD"), new HostedKeep(Path.Combine(_data, "keep"), "1.0.0-test"), play.Follower, new Nearby(), null, null, (by, reach) =>
            {
                reach.Address = "127.0.0.1";
                return WebSocketCarrier.Open(reach);
            });
            link.WishChanged += play.Hears;
            link.Tried += (Action<WishNotice>)Delegate.CreateDelegate(typeof(Action<WishNotice>), _lobby, "MacSays");
            Field("_link").SetValue(_lobby, link);
            typeof(QuestLobby).GetMethod("Go", Inst).Invoke(_lobby, new[] { Enum.Parse(typeof(QuestLobby).GetNestedType("Page", BindingFlags.NonPublic), "Connecting") });
            link.Choose(_mac.Found);
            yield return Until(() => link.State == LinkState.WantsCode, "no code is wanted");
            Assert.IsTrue(link.Type(_mac.Code));
            yield return Until(() => link.State == LinkState.Lobby, "it is not let in");
            link.Enter();
            yield return Until(() => link.State == LinkState.Playing && play.Follower.World != null, "there is no world");
            yield return Frames(2);
        }

        IEnumerator OpensTheMenu()
        {
            yield return Press(GamepadButton.West);
            Assert.IsTrue(Of<bool>("_menu"));
        }

        [UnityTest]
        public IEnumerator TheMacSaysWhatItHeardAndItCannotBeBuiltFromThere()
        {
            yield return InAWorld(true);
            Voice voice = Of<HostedPlay>("_play").Voice;
            Assert.IsTrue(voice.enabled);
            yield return OpensTheMenu();
            Seen("9-pause-menu");
            yield return Chooses("Help & voice");
            yield return Chooses("Try the microphone");
            Assert.AreEqual((true, false), (_ear.IsOpen, voice.enabled));
            yield return Hears(1f, FakeEar.Speech());
            yield return Press(GamepadButton.South);        // talk, as in the world: no wish comes of it
            Assert.IsTrue(_ear.IsOpen);
            yield return Hears(2.5f, FakeEar.Speech());
            CollectionAssert.AreEqual(new[] { "Play it back", "Try again", "What did the Mac hear?", "Back" }, Rows);
            StringAssert.Contains("free", Detail);
            Seen("10-good-beside-a-mac");
            yield return Frames(30);
            Assert.AreEqual(0, _mac.Wished.Count, "nobody has asked the Mac");
            yield return Chooses("What did the Mac hear?");
            yield return Until(() => _mac.Wished.Count == 1, "the Mac was not asked");
            Assert.AreEqual(("audio/wav", "always"), (_mac.Wished[0].Type, _mac.Wished[0].Check));
            Assert.AreEqual("The Mac is listening to it", Heading);
            CollectionAssert.AreEqual(new[] { "Play it back", "Try again", "Back" }, Rows, "once is enough");
            Seen("11-the-mac-listens");
            string request = _mac.Wished[0].Request;
            _mac.Says("k", "turn", "request", request, "state", "transcribing", "told", 0);
            _mac.Says("k", "told", "request", request, "i", 1, "s", Hosted.Said("op", "transcript", "text", "Build me a red boat with a <b>tall</b> mast, a little cabin and a lamp on top of it"));
            _mac.Says("k", "turn", "request", request, "state", "stopped", "code", "check", "told", 1, "asked", 0, "landed", 0);
            yield return Until(() => Of<string>("_tried") == null, "it never ended");
            yield return Frames(2);
            Assert.AreEqual("The Mac heard", Heading);
            StringAssert.StartsWith("“Build me a red boat", Detail);
            StringAssert.Contains("nothing is built", Detail);
            CollectionAssert.AreEqual(new[] { "Play it back", "Try again", "Back" }, Rows, "there is no way to have it built");
            Seen("12-the-mac-heard");

            // it made out nothing, and can be asked once more; and then they leave before it answers
            yield return Chooses("Try again");
            Assert.AreEqual("Say something", Heading);
            yield return Hears(3.5f, FakeEar.Speech());
            yield return Chooses("What did the Mac hear?");
            yield return Until(() => _mac.Wished.Count == 2, "the Mac was not asked");
            _mac.Says("k", "turn", "request", _mac.Wished[1].Request, "state", "failed", "code", "not_heard", "told", 0, "asked", 0, "landed", 0);
            yield return Until(() => Heading == "The Mac heard no words", "nothing is said");
            Seen("13-no-words");
            yield return Chooses("What did the Mac hear?");
            yield return Until(() => _mac.Wished.Count == 3, "the Mac was not asked again");
            yield return Press(GamepadButton.West);
            Assert.AreEqual((false, "Connecting"), (Of<bool>("_menu"), Page));
            NothingIsLeft("going back into the world");
            yield return Until(() => _mac.All.Contains("\"k\":\"stop\",\"request\":\"" + _mac.Wished[2].Request + "\""), "the Mac goes on with it");
            // one that they had left before the Mac had it
            typeof(QuestLobby).GetMethod("MacSays", Inst).Invoke(_lobby, new object[] { new WishNotice { Request = "0123456789abcdef", State = "heard" } });
            yield return Until(() => _mac.All.Contains("\"k\":\"stop\",\"request\":\"0123456789abcdef\""), "the Mac goes on with one for nobody");

            // and the next time they talk is a wish as ever
            yield return Until(() => voice.enabled, "nobody hears them");
            yield return Down(GamepadButton.South);
            Assert.IsTrue(voice.Recording && _ear.IsOpen);
            for (float until = Time.time + 0.6f; Time.time < until;) { _ear.Hears(0.05f, FakeEar.Speech()); yield return null; }
            yield return Down();
            yield return Until(() => _mac.Wished.Count == 4, "the wish");
            Assert.AreEqual(("audio/wav", "unsure", false), (_mac.Wished[3].Type, _mac.Wished[3].Check, _ear.IsOpen));
        }

        /// <summary>Check my words first (#185), from the switch to what the Mac is sent, and nothing of the words is left behind.</summary>
        [UnityTest]
        public IEnumerator WhoWantsToSeeTheirWordsFirstIsShownThemAndSaysWhatIsBuilt()
        {
            yield return InAWorld(true);
            HostedPlay play = Of<HostedPlay>("_play");
            Field("_holds").SetValue(_lobby, (Func<UnityEngine.XR.XRNode, bool>)(_ => true));
            var trigger = new InputAction("Test trigger", InputActionType.Value, "<Gamepad>/rightTrigger");
            trigger.Enable();
            _actions.Add(trigger);
            typeof(Rig).GetField("_triggerR", Inst).SetValue(_rig, trigger);

            yield return OpensTheMenu();
            CollectionAssert.DoesNotContain(Rows, "Try the microphone", "it is on the page of the voice");
            yield return Chooses("Help & voice");
            CollectionAssert.AreEqual(new[] { "First build, step by step", "Try the microphone", "Check my words first: Off", "Back" }, Rows);
            Seen("14-voice");
            yield return Chooses("Check my words first: Off");
            CollectionAssert.AreEqual(new[] { "First build, step by step", "Try the microphone", "Check my words first: On", "Back" }, Rows);
            Seen("15-voice-checks");
            yield return Press(GamepadButton.East);
            Assert.AreEqual((true, "Connecting"), (Of<bool>("_menu"), Page), "back where they came from");
            yield return Press(GamepadButton.East);
            yield return Until(() => play.Voice.enabled, "they are not back in the world");

            Transform card = play.Terminal.transform.Find("What was heard");
            IEnumerator Says(string words)
            {
                int before = _mac.Wished.Count;
                yield return Down(GamepadButton.South);
                for (float until = Time.time + 0.6f; Time.time < until;) { _ear.Hears(0.05f, FakeEar.Speech()); yield return null; }
                yield return Down();
                yield return Until(() => _mac.Wished.Count == before + 1, "the Mac was not asked");
                Assert.AreEqual("always", _mac.Wished[before].Check);
                string request = _mac.Wished[before].Request;
                _mac.Says("k", "told", "request", request, "i", 1, "s", Hosted.Said("op", "transcript", "text", words));
                _mac.Says("k", "turn", "request", request, "state", "stopped", "code", "check", "message", "x", "told", 1, "asked", 0, "landed", 0);
                yield return Until(() => card.gameObject.activeInHierarchy, "it is not shown");
            }
            yield return Says("put fifteen trees by the door");
            var build = (RectTransform)card.Find("Build it");
            for (float until = Time.unscaledTime + 0.6f; Time.unscaledTime < until;)
            {
                _rig.RightHand.position = _rig.Head.position + new Vector3(0.25f, -0.4f, 0.3f);
                _rig.RightHand.rotation = Quaternion.LookRotation(build.TransformPoint(build.rect.center) - _rig.RightHand.position);
                yield return null;
            }
            for (int i = 0; i < 2; i++)     // twice, as whoever doubts that it was felt
            {
                InputSystem.QueueStateEvent(_pad, new GamepadState { rightTrigger = 1f });
                yield return Frames(3);
                yield return Down();
            }
            yield return Until(() => _mac.Wished.Count == 2, "nothing is built");
            yield return Frames(30);
            Assert.AreEqual(2, _mac.Wished.Count, "it is built twice");
            Assert.AreEqual((_mac.Wished[0].Request, "application/json", "put fifteen trees by the door"),
                (_mac.Wished[1].Checked, _mac.Wished[1].Type, MiniJson.ParseObject(_mac.Wished[1].Body).Text("text")));
            _mac.Says("k", "turn", "request", _mac.Wished[1].Request, "state", "done", "told", 0, "asked", 1, "landed", 0);

            // no is no, and the Mac hears nothing of it
            yield return Says("and a blue hat");
            for (float until = Time.unscaledTime + 0.6f; Time.unscaledTime < until;) yield return null;
            yield return Press(GamepadButton.East);
            yield return Frames(30);
            Assert.AreEqual((false, 3, (HostedDraft)null), (card.gameObject.activeInHierarchy, _mac.Wished.Count, Link.Draft));

            // the line breaks before they say yes
            yield return Says("and a red boat");
            _mac.Cut();
            yield return Until(() => Link.State == LinkState.Paused, "the line holds");
            yield return Until(() => Link.State == LinkState.Playing, "they don't come back");
            string Printed() => string.Join(" ", play.Terminal.GetComponentsInChildren<TextMeshPro>(true).Where(row => row.name.StartsWith("Row")).Reverse().Select(row => row.text));
            yield return Until(() => Printed().Contains("too much has happened since"), "nothing is said of it");
            Assert.IsFalse(card.gameObject.activeInHierarchy);
            Assert.AreEqual(4, _mac.Wished.Count);

            Object.DestroyImmediate(_app);
            foreach (string file in Directory.GetFiles(_data, "*", SearchOption.AllDirectories))
                foreach (string never in new[] { "fifteen", "blue hat", "red boat" }) StringAssert.DoesNotContain(never, File.ReadAllText(file), file);
        }

        [UnityTest]
        public IEnumerator WhomTheyLookAtIsSaidToTheMacWithTheirWords()
        {
            byte[] world;
            using (var mac = new OwnWorld())
            {
                yield return PlayedService.Until(() => mac.Authority.Stands, "there is no ground");
                mac.Play("{'op':'spawn','id':'ann','asset':'knight','name':'Ann','behavior':'still','at':[0,0,3]}");
                world = mac.Authority.Snapshot();
            }
            yield return InAWorld(false, world);
            HostedPlay play = Of<HostedPlay>("_play");
            foreach (bool away in new[] { false, true })
            {
                _rig.Head.rotation = Quaternion.Euler(0f, away ? 180f : 0f, 0f);
                int before = _mac.Wished.Count;
                yield return Down(GamepadButton.South);
                for (float until = Time.time + 0.6f; Time.time < until;) { _ear.Hears(0.05f, FakeEar.Speech()); yield return null; }
                yield return Down();
                Assert.IsTrue(play.Type("good morning"));
                yield return Until(() => _mac.Wished.Count == before + 2, "the Mac was not asked");
                foreach (StandInMac.Came each in _mac.Wished.Skip(before)) Assert.AreEqual(away ? null : "ann", each.To, each.Type);
            }
        }

        [UnityTest]
        public IEnumerator WithoutTheMacTheTestIsOverAndAnOlderOneIsNotAsked([Values(false, true)] bool plays)
        {
            yield return InAWorld(false);
            yield return OpensTheMenu();
            yield return Chooses("Help & voice");
            yield return Chooses("Try the microphone");
            yield return Hears(plays ? 3.5f : 1f, FakeEar.Speech());
            CollectionAssert.DoesNotContain(Rows, "What did the Mac hear?");
            if (plays) yield return Press(GamepadButton.South);
            Assert.AreEqual((plays, !plays), (Plays, _ear.IsOpen));
            int said = _mac.Wished.Count;
            _mac.Cut();
            yield return Until(() => Link.State == LinkState.Paused, "the line holds");
            yield return Frames(2);
            Assert.AreEqual("Connecting", Page);
            NothingIsLeft("the Mac has gone");
            Assert.AreEqual((0, 0), (said, _mac.Wished.Count));
        }
    }
}
