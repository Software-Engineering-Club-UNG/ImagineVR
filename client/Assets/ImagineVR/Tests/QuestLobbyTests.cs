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
    /// <summary>The home of the headset's app, from which one goes into a Mac's world or plays alone.</summary>
    public sealed class QuestLobbyTests
    {
        string _data, _dataBefore;
        Role _role;
        GameObject _app;

        [SetUp]
        public void SetUp()
        {
            Sfx.Init(null);      // kept outside what is destroyed after each test
            _dataBefore = ImagineApp.DataFolder;
            _role = Startup.Role;
            ImagineApp.DataFolder = _data = Path.Combine(Path.GetTempPath(), "imaginevr-lobby-tests-" + Guid.NewGuid().ToString("N"));
            ImagineApp.Quiet = true;
        }

        [TearDown]
        public void TearDown()
        {
            if (_app != null) Object.DestroyImmediate(_app);
            Library.ForgetMade();
            Startup.Role = _role;
            ImagineApp.DataFolder = _dataBefore;
            ImagineApp.Quiet = ImagineApp.Typing = false;
            if (Directory.Exists(_data)) Directory.Delete(_data, true);
        }

        static int Count<T>() where T : Component => Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length;

        [UnityTest]
        public IEnumerator ThereIsNoWorldInTheLobbyAndWhoeverPlaysAloneHasTheAppAsItWas()
        {
            _app = new GameObject("App");
            QuestLobby lobby = _app.AddComponent<QuestLobby>();
            for (int i = 0; i < 3; i++) yield return null;
            Assert.AreEqual((0, 1), (Count<World>(), Count<HostedPlay>()));
            Assert.IsFalse(Object.FindAnyObjectByType<Voice>(FindObjectsInactive.Include).enabled, "nobody listens in the lobby");
            Assert.IsFalse(Object.FindAnyObjectByType<Terminal>(FindObjectsInactive.Include).gameObject.activeInHierarchy);

            typeof(QuestLobby).GetMethod("Standalone", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null).Invoke(lobby, null);
            for (int i = 0; i < 3; i++) yield return null;
            Assert.AreEqual((1, 0, 0), (Count<ImagineApp>(), Count<QuestLobby>(), Count<HostedPlay>()));
            Assert.AreEqual((1, 1, 1, 1), (Count<World>(), Count<Rig>(), Count<Terminal>(), Count<Voice>()));
            ImagineApp app = _app.GetComponent<ImagineApp>();
            Assert.IsTrue(app.Voice.enabled && app.Rig.LeftGrabber.enabled && app.Rig.RightGrabber.enabled);
        }

        sealed class FakeSaveDisk : IHostedSaveDisk
        {
            readonly (string Path, string Name)[] _items =
            {
                ("s1", "One"), ("s2", "Two"), ("s3", "Three"), ("s4", "Four"), ("s5", "Five"), ("s6", "Six")
            };
            public string Hash(string name) => null;
            public string WriteSnapshot(string name, byte[] data, string sha256, bool isBack, bool begun) => null;
            public byte[] PackSnapshot(string name, long g, out string sha256) { sha256 = null; return null; }
            public bool KeepPoint(ReturnPoint point) => true;
            public ReturnPoint ReadPoint() => null;
            public string PathOf(string name) => name;
            public int Looks;
            public IReadOnlyList<(string Path, string Name)> ListNamed() { Looks++; return _items; }
        }

        /// <summary>The panel as it is just now, left in $CHECK_OUT to be looked at.</summary>
        internal static void Pictured(RectTransform panel, string name)
        {
            Canvas.ForceUpdateCanvases();
            Camera cam = panel.GetComponent<Canvas>().worldCamera;
            var stood = new Pose(cam.transform.position, cam.transform.rotation);
            cam.transform.SetPositionAndRotation(panel.position - panel.forward * 0.95f, panel.rotation);
            Pictured(cam, name);
            cam.transform.SetPositionAndRotation(stood.position, stood.rotation);
        }

        /// <summary>What is before that camera, from where it is.</summary>
        internal static void Pictured(Camera cam, string name)
        {
            if (!(Environment.GetEnvironmentVariable("CHECK_OUT") is string kept)) return;
            var eye = new RenderTexture(1200, 960, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            cam.targetTexture = eye;
            cam.Render();
            cam.targetTexture = null;
            RenderTexture was = RenderTexture.active;
            RenderTexture.active = eye;
            var picture = new Texture2D(eye.width, eye.height, TextureFormat.RGB24, false);
            picture.ReadPixels(new Rect(0, 0, eye.width, eye.height), 0, 0);
            picture.Apply();
            RenderTexture.active = was;
            File.WriteAllBytes(Path.Combine(kept, name + ".png"), picture.EncodeToPNG());
            Object.DestroyImmediate(picture);
            Object.DestroyImmediate(eye);
        }

        [UnityTest]
        public IEnumerator InTheirWorstCaseLobbyPausePrivacyAndSavesCanStillBeReadAndReached()
        {
            _app = new GameObject("App");
            QuestLobby lobby = _app.AddComponent<QuestLobby>();
            yield return null;

            const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo fLink = typeof(QuestLobby).GetField("_link", Inst);
            FieldInfo fMenu = typeof(QuestLobby).GetField("_menu", Inst);
            FieldInfo fPage = typeof(QuestLobby).GetField("_page", Inst);
            FieldInfo fOptions = typeof(QuestLobby).GetField("_options", Inst);
            FieldInfo fSavesFrom = typeof(QuestLobby).GetField("_savesFrom", Inst);
            FieldInfo fPrivacyFrom = typeof(QuestLobby).GetField("_privacyFrom", Inst);
            MethodInfo mConnected = typeof(QuestLobby).GetMethod("Connected", Inst);
            MethodInfo mChoices = typeof(QuestLobby).GetMethod("Choices", Inst);
            Type pageType = typeof(QuestLobby).GetNestedType("Page", BindingFlags.NonPublic);
            object pageConnecting = Enum.Parse(pageType, "Connecting");
            object pagePrivacy = Enum.Parse(pageType, "Privacy");
            object pageSaves = Enum.Parse(pageType, "Saves");

            // Swap _link for one with a seeded FakeSaveDisk and worst-case Seat flags
            var oldLink = (MacLink)fLink.GetValue(lobby);
            oldLink.Dispose();
            var keep = new HostedKeep(Path.Combine(_data, "keep"), "1.0.0-test");
            var link = new MacLink(HeadsetSelf.Here("ABCD"), keep, Object.FindAnyObjectByType<HostedPlay>().Follower, new Nearby(), null, null, null, new FakeSaveDisk());
            fLink.SetValue(lobby, link);
            typeof(QuestLobby).GetField("_looked", Inst).SetValue(lobby, false);
            typeof(QuestLobby).GetMethod("LookAtDisk", Inst).Invoke(lobby, null);
            try
            {
                object seat = typeof(MacLink).GetField("_seat", Inst).GetValue(link);
                void SetSeat(string prop, object val) => seat.GetType().GetProperty(prop).GetSetMethod(true).Invoke(seat, new[] { val });
                SetSeat("Participant", "p1");
                SetSeat("Connected", true);
                SetSeat("State", "connected");
                SetSeat("WatchEnabled", true);
                SetSeat("HelpEnabled", true);
                SetSeat("MischiefEnabled", true);
                SetSeat("RoverEnabled", true);
                SetSeat("ResearchEnabled", true);
                SetSeat("ResearchVersion", 2L);
                typeof(MacLink).GetField("_remembered", Inst).SetValue(link, false);

                var options = (IList)fOptions.GetValue(lobby);
                string[] Labels() => options.Cast<object>().Select(o => (string)o.GetType().GetField("Item1").GetValue(o)).ToArray();

                // Worst-case Lobby
                options.Clear();
                object[] connArgs = { LinkState.Lobby, null, null };
                mConnected.Invoke(lobby, connArgs);
                string[] lobbyLabels = Labels();
                CollectionAssert.Contains(lobbyLabels, "Try the microphone");
                Assert.LessOrEqual(lobbyLabels.Length, 8, "Lobby exceeded 8 rows: " + string.Join(", ", lobbyLabels));
                CollectionAssert.Contains(lobbyLabels, "Disconnect");
                CollectionAssert.Contains(lobbyLabels, "Return to Host only");
                CollectionAssert.Contains(lobbyLabels, "Watching & privacy");
                CollectionAssert.Contains(lobbyLabels, "Remember this Mac");

                // Worst-case Playing pause menu
                SetSeat("State", "active");
                SetSeat("Entered", true);
                fMenu.SetValue(lobby, true);
                options.Clear();
                connArgs = new object[] { LinkState.Playing, null, null };
                mConnected.Invoke(lobby, connArgs);
                string[] pauseLabels = Labels();
                // (one more than there is room for, and only while they are watched: the last is one step up from the first, and the foot says how many there are)
                Assert.LessOrEqual(pauseLabels.Length, 9, "Pause menu exceeded 9 rows: " + string.Join(", ", pauseLabels));
                Assert.AreEqual("Disconnect", pauseLabels.Last());
                CollectionAssert.Contains(pauseLabels, "Help & voice");
                CollectionAssert.Contains(pauseLabels, "Disconnect");
                CollectionAssert.Contains(pauseLabels, "Return to Host only");
                CollectionAssert.Contains(pauseLabels, "Watching & privacy");
                CollectionAssert.Contains(pauseLabels, "Saves");
                CollectionAssert.Contains(pauseLabels, "Type a request");

                // Worst-case Privacy subpage
                fPage.SetValue(lobby, pagePrivacy);
                fPrivacyFrom.SetValue(lobby, pageConnecting);
                // all of it can be read above the choices, and what becomes of their words is said whether or not they are watched (#324)
                var detail = (TMPro.TextMeshProUGUI)typeof(QuestLobby).GetField("_detail", Inst).GetValue(lobby);
                string[] Privacy(bool watched, params string[] says)
                {
                    SetSeat("WatchEnabled", watched);
                    options.Clear();
                    var words = new object[] { null, null };
                    mChoices.Invoke(lobby, words);
                    ((TMPro.TextMeshProUGUI)typeof(QuestLobby).GetField("_heading", Inst).GetValue(lobby)).text = (string)words[0];
                    detail.text = (string)words[1];
                    typeof(QuestLobby).GetMethod("Draw", Inst).Invoke(lobby, new object[] { LinkState.Playing });
                    Assert.LessOrEqual(detail.GetPreferredValues(detail.text, detail.rectTransform.rect.width, 0f).y, detail.rectTransform.rect.height, "it runs into the choices: " + detail.text);
                    foreach (string named in says.Concat(new[] { "Research keeps your words on the Mac", "may go to its AI" })) StringAssert.Contains(named, detail.text);
                    Pictured((RectTransform)detail.transform.parent, watched ? "privacy" : "privacy-not-watched");
                    return Labels();
                }
                Privacy(false, "Watch shows the Mac your world", "never sound, saves or keys");
                string[] privacyLabels = Privacy(true, "Help", "Mischief", "sends them away");
                Assert.LessOrEqual(privacyLabels.Length, 8, "Privacy exceeded 8 rows: " + string.Join(", ", privacyLabels));
                CollectionAssert.Contains(privacyLabels, "Delete session research");
                CollectionAssert.IsSubsetOf(new[] { "Watch on Mac: On", "Help from Mac: On", "Mischief from Mac: On", "Rover (toy car): On" }, privacyLabels, "each leave is seen, and has a switch of its own");
                CollectionAssert.Contains(privacyLabels, "Return to Host only");
                CollectionAssert.Contains(privacyLabels, "Back");

                // Worst-case Saves subpage with 6 solo saves (paged) while Playing
                fPage.SetValue(lobby, pageSaves);
                fSavesFrom.SetValue(lobby, pageConnecting);
                options.Clear();
                mChoices.Invoke(lobby, new object[] { null, null });
                string[] savesLabels = Labels();
                Assert.LessOrEqual(savesLabels.Length, 8, "Saves exceeded 8 rows: " + string.Join(", ", savesLabels));
                CollectionAssert.Contains(savesLabels, "Save current world");
                CollectionAssert.Contains(savesLabels, "Next");
                CollectionAssert.Contains(savesLabels, "Back");
            }
            finally
            {
                link.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator WhatIsChosenIsAlwaysOnShowAndNoFrameLooksThroughTheSaves()
        {
            _app = new GameObject("App");
            QuestLobby lobby = _app.AddComponent<QuestLobby>();
            yield return null;
            const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo Field(string name) => typeof(QuestLobby).GetField(name, Inst);
            ((MacLink)Field("_link").GetValue(lobby)).Dispose();
            var disk = new FakeSaveDisk();
            Field("_link").SetValue(lobby, new MacLink(HeadsetSelf.Here("ABCD"), new HostedKeep(Path.Combine(_data, "keep"), "1.0.0-test"),
                Object.FindAnyObjectByType<HostedPlay>().Follower, new Nearby(), null, null, null, disk));
            Field("_looked").SetValue(lobby, false);
            for (int i = 0; i < 10; i++) yield return null;
            Assert.AreEqual(1, disk.Looks, "every save was opened in every frame");

            lobby.enabled = false;
            ((IList)Field("_options").GetValue(lobby)).Clear();
            MethodInfo option = typeof(QuestLobby).GetMethod("Option", Inst), draw = typeof(QuestLobby).GetMethod("Draw", Inst);
            for (int i = 0; i < 12; i++) option.Invoke(lobby, new object[] { "choice " + i, (Action)(() => { }) });
            var labels = (TMPro.TextMeshProUGUI[])Field("_labels").GetValue(lobby);
            var focus = (Component)Field("_focus").GetValue(lobby);
            foreach (int chosen in new[] { 0, 7, 8, 11, 5, 0 })
            {
                Field("_selected").SetValue(lobby, chosen);
                draw.Invoke(lobby, new object[] { LinkState.Playing });
                int row = Array.FindIndex(labels, each => each.text.EndsWith("choice " + chosen));
                Assert.That(row, Is.InRange(0, 7), "choice " + chosen + " can't be seen");
                StringAssert.StartsWith("›", labels[row].text);
                Assert.Less(Mathf.Abs(((RectTransform)focus.transform).anchoredPosition.y - labels[row].rectTransform.anchoredPosition.y), 24f, "another one is lit than is chosen");
            }
        }

        [UnityTest]
        public IEnumerator AnOlderVersionIsChosenOnThePanelAndSentToTheMacAsACopy()
        {
            _app = new GameObject("App");
            QuestLobby lobby = _app.AddComponent<QuestLobby>();
            yield return null;
            const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo Field(string name) => typeof(QuestLobby).GetField(name, Inst);
            string worlds = Path.Combine(_data, "worlds");
            var disk = new HostedSaveDisk(worlds);
            foreach (string sky in new[] { "dawn", "dusk" })
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes("{\"op\":\"sky\",\"preset\":\"" + sky + "\"}\n");
                Assert.IsNull(disk.WriteSnapshot("castle", bytes, null, false, false));
            }
            ((MacLink)Field("_link").GetValue(lobby)).Dispose();
            var link = new MacLink(HeadsetSelf.Here("ABCD"), new HostedKeep(Path.Combine(_data, "keep"), "1.0.0-test"),
                Object.FindAnyObjectByType<HostedPlay>().Follower, new Nearby(), null, null, null, disk);
            Field("_link").SetValue(lobby, link);
            object seat = typeof(MacLink).GetField("_seat", Inst).GetValue(link);
            ((HostedShelf)seat.GetType().GetField("Saves").GetValue(seat)).Seat("p1", "inst1");
            lobby.enabled = false;

            var options = (List<(string Label, Action Do)>)Field("_options").GetValue(lobby);
            var words = new object[2];
            void Shows()
            {
                typeof(QuestLobby).GetMethod("LookAtDisk", Inst).Invoke(lobby, null);
                options.Clear();
                typeof(QuestLobby).GetMethod("Choices", Inst).Invoke(lobby, words);
                ((TMPro.TextMeshProUGUI)Field("_heading").GetValue(lobby)).text = (string)words[0];
                ((TMPro.TextMeshProUGUI)Field("_detail").GetValue(lobby)).text = (string)words[1];
                typeof(QuestLobby).GetMethod("Draw", Inst).Invoke(lobby, new object[] { LinkState.Lobby });
            }
            void Chooses(string start)
            {
                Shows();
                options.First(each => each.Label.StartsWith(start)).Do();
            }
            Type page = typeof(QuestLobby).GetNestedType("Page", BindingFlags.NonPublic);
            typeof(QuestLobby).GetMethod("OpenSaves", Inst).Invoke(lobby, new[] { Enum.Parse(page, "Connecting") });
            Chooses("Older versions");
            Chooses("castle · 1 older");
            Shows();
            Pictured((RectTransform)((Component)Field("_heading").GetValue(lobby)).transform.parent, "older");
            Assert.AreEqual("castle", words[0]);
            Chooses("Open as a copy · ");
            CollectionAssert.AreEquivalent(new[] { "castle", "castle copy" }, link.ListSoloSaves().Select(each => each.Name));
            StringAssert.Contains("Sending \"castle copy\" to the Mac", (string)Field("_saveNotice").GetValue(lobby));
            StringAssert.Contains("dawn", File.ReadAllText(disk.PathOf("castle copy")));
            StringAssert.Contains("dusk", File.ReadAllText(disk.PathOf("castle")));
        }

        /// <summary>A headset that is taken off may never wake its app again. That is no crash, and its log has to say so (#323).</summary>
        [UnityTest]
        public IEnumerator PutAwayItsLogSaysSo()
        {
            _app = new GameObject("App");
            QuestLobby lobby = _app.AddComponent<QuestLobby>();
            yield return null;
            FieldInfo link = typeof(QuestLobby).GetField("_link", BindingFlags.Instance | BindingFlags.NonPublic);
            ((MacLink)link.GetValue(lobby)).Dispose();
            string logs = Path.Combine(_data, "logs");
            var trace = new HeadsetTrace(logs, "1.0.0-test", () => HostedClock.Now);
            trace.Game("5c0f9a1be2d34876");
            trace.Write("link", 1, 0, null, null, "what", "open");
            link.SetValue(lobby, new MacLink(HeadsetSelf.Here("ABCD"), new HostedKeep(Path.Combine(_data, "keep"), "1.0.0-test"), Object.FindAnyObjectByType<HostedPlay>().Follower, new Nearby(), trace));
            bool Away() => Directory.Exists(logs) && Directory.GetFiles(logs, "held-*").Any(each => Hosted.Peeks(each).Last().EndsWith("\"away\":true}"));
            for (float until = Time.realtimeSinceStartup + 1.5f; Time.realtimeSinceStartup < until;) yield return null;
            Assert.IsFalse(Away());
            _app.SendMessage("OnApplicationPause", true);
            for (float until = Time.realtimeSinceStartup + 5f; !Away() && Time.realtimeSinceStartup < until;) yield return null;
            Assert.IsTrue(Away());
        }

        /// <summary>The last world of a Mac is on the first panel, and there has to be a way there from the end of a session.</summary>
        [UnityTest]
        public IEnumerator BackLeadsToTheFirstPanelAfterASessionHasEnded()
        {
            _app = new GameObject("App");
            QuestLobby lobby = _app.AddComponent<QuestLobby>();
            yield return null;
            const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo Field(string name) => typeof(QuestLobby).GetField(name, Inst);
            string Heading() => ((TMPro.TextMeshProUGUI)Field("_heading").GetValue(lobby)).text;
            Type page = typeof(QuestLobby).GetNestedType("Page", BindingFlags.NonPublic);
            typeof(QuestLobby).GetMethod("Go", Inst).Invoke(lobby, new[] { Enum.Parse(page, "Connecting") });
            Field("_hadSession").SetValue(lobby, true);
            yield return null;
            Assert.AreEqual("Connection ended", Heading());
            var options = (List<(string Label, Action Do)>)Field("_options").GetValue(lobby);
            CollectionAssert.Contains(options.Select(each => each.Label), "Your own world");
            options.Single(each => each.Label == "Back").Do();
            for (int i = 0; i < 3; i++) yield return null;
            Assert.AreEqual("ImagineVR", Heading(), "Back did nothing");
        }

        [Test]
        public void EveryLetterCanBeReachedWithTheStickAndAsMuchCanBeWrittenAsOneWishMayHave()
        {
            _app = new GameObject("App", typeof(RectTransform), typeof(Canvas));
            var pad = new KeyPad(_app.transform);
            float now = 0f;
            void Step(float x, float y) { pad.Steer(new Vector2(x, y), now += 1f); pad.Steer(Vector2.zero, now += 1f); }
            void To(string label)
            {
                for (int row = 0; row < 5; row++, Step(0f, -1f))
                    for (int i = 0; i < 10; i++, Step(1f, 0f))
                        if (pad.On == label) return;
                Assert.Fail("there is no way to " + label);
            }
            To("Send");
            Assert.AreEqual(KeyPad.Act.None, pad.Press(), "nothing is written yet");
            foreach (string each in new[] { "2", "Space", "r", "e", "d", "Space", "d", "o", "g", "g", "Delete", "s", ".", "'", "z" }) { To(each); Assert.AreEqual(KeyPad.Act.Wrote, pad.Press(), each); }
            Assert.AreEqual("2 red dogs.'z", pad.Text);
            To("Send");
            Assert.AreEqual((KeyPad.Act.Send, "2 red dogs.'z"), (pad.Press(), pad.Text), "it is kept until it went");
            pad.Clear();
            To("Space");
            Assert.AreEqual(KeyPad.Act.Wrote, pad.Press());
            To("Send");
            Assert.AreEqual(KeyPad.Act.None, pad.Press(), "a blank is no wish");
            To("m");
            for (int i = 0; i < 700; i++) pad.Press();
            Assert.AreEqual(KeyPad.Longest, pad.Text.Length);
            Assert.Less(pad.Draft.Length, 92, "two lines are all there is room for");
            StringAssert.EndsWith("m_", pad.Draft);
            // it goes on while the stick is kept there, and not with every frame
            To("q");
            for (int i = 0; i < 25; i++) pad.Steer(Vector2.right, now + 1f + i / 60f);
            Assert.AreEqual("w", pad.On);
            for (int i = 25; i < 60; i++) pad.Steer(Vector2.right, now + 1f + i / 60f);
            CollectionAssert.Contains(new[] { "t", "y", "u", "i" }, pad.On);
        }

        /// <summary>Who can't or won't speak writes it, by pointing, and the world hears nothing of that but the wish.</summary>
        [UnityTest]
        public IEnumerator AWishCanBeTypedInTheHeadsetAndGoesOnceAndWhatDidNotGoIsKept()
        {
            const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo Field(string name) => typeof(QuestLobby).GetField(name, Inst);
            Gamepad pad = InputSystem.AddDevice<Gamepad>();
            var actions = new List<InputAction>();
            var focus = InputSystem.settings.editorInputBehaviorInPlayMode;
            var behind = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            var eye = new RenderTexture(1280, 1024, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            try
            {
                _app = new GameObject("App");
                QuestLobby lobby = _app.AddComponent<QuestLobby>();
                yield return null;
                lobby.enabled = false;
                var rig = (Rig)Field("_rig").GetValue(lobby);
                var play = (HostedPlay)Field("_play").GetValue(lobby);
                var letters = (KeyPad)Field("_letters").GetValue(lobby);
                var panel = (RectTransform)Field("_panel").GetValue(lobby);
                rig.enabled = false;
                Application.onBeforeRender -= (UnityEngine.Events.UnityAction)Delegate.CreateDelegate(typeof(UnityEngine.Events.UnityAction), rig, "UpdateHandPoses");
                void Is(string field, InputActionType type, string control)
                {
                    var action = new InputAction("Test" + field, type, "<Gamepad>/" + control);
                    action.Enable();
                    actions.Add(action);
                    typeof(Rig).GetField(field, Inst).SetValue(rig, action);
                }
                Is("_stickR", InputActionType.Value, "rightStick");
                Is("_triggerR", InputActionType.Value, "rightTrigger");
                Is("_talk", InputActionType.Button, "buttonSouth");
                Is("_alt", InputActionType.Button, "buttonEast");
                typeof(Rig).GetField("<XrActive>k__BackingField", Inst).SetValue(rig, true);
                Tracked hand = rig.RightHand.gameObject.AddComponent<Tracked>();      // or it would glide to where it is put
                Type pages = typeof(QuestLobby).GetNestedType("Page", BindingFlags.NonPublic);
                object typing = Enum.Parse(pages, "Typing"), connecting = Enum.Parse(pages, "Connecting");
                MethodInfo go = typeof(QuestLobby).GetMethod("Go", Inst), write = typeof(QuestLobby).GetMethod("Write", Inst), choices = typeof(QuestLobby).GetMethod("Choices", Inst),
                    draw = typeof(QuestLobby).GetMethod("Draw", Inst);
                object Page() => Field("_page").GetValue(lobby);
                bool Menu() => (bool)Field("_menu").GetValue(lobby);
                string text = "";
                IEnumerator Frames(int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        yield return null;
                        if (!Page().Equals(typing)) continue;
                        var said = new object[] { null, null };
                        ((IList)Field("_options").GetValue(lobby)).Clear();
                        choices.Invoke(lobby, said);
                        text = (string)said[1];
                        ((TMPro.TextMeshProUGUI)Field("_heading").GetValue(lobby)).text = (string)said[0];
                        ((TMPro.TextMeshProUGUI)Field("_detail").GetValue(lobby)).text = text;
                        letters.Show(true);
                        write.Invoke(lobby, null);
                        draw.Invoke(lobby, new object[] { LinkState.Playing });
                    }
                }
                IEnumerator Pulls(float much) { InputSystem.QueueDeltaStateEvent(pad.rightTrigger, much); return Frames(3); }
                void PointAt(string label)
                {
                    var key = (RectTransform)panel.Find("Letters/Key " + label);
                    Vector3 at = key.TransformPoint(key.rect.center);
                    Vector3 from = at - panel.forward * 1.2f + new Vector3(0.2f, -0.4f, 0f);
                    hand.Put(from, Quaternion.LookRotation(at - from));
                }
                IEnumerator Taps(string label)
                {
                    PointAt(label);
                    yield return Pulls(1f);
                    yield return Pulls(0f);
                }

                var sent = new List<string>();
                bool goes = false;
                play.Types = (wish, _) => { sent.Add(wish); return goes ? "1111222233334444" : null; };
                Field("_menu").SetValue(lobby, true);
                // the trigger that is held as it opens writes nothing
                PointAt("a");
                InputSystem.QueueDeltaStateEvent(pad.rightTrigger, 1f);
                yield return null;
                go.Invoke(lobby, new[] { typing });
                yield return Frames(4);
                Assert.AreEqual("", letters.Text);
                yield return Pulls(0f);
                foreach (string each in new[] { "a", "Space", "c", "a", "t" }) yield return Taps(each);
                Assert.AreEqual("a cat", letters.Text);
                StringAssert.EndsWith("a cat_", text);

                rig.Cam.targetTexture = eye;
                rig.Head.SetPositionAndRotation(panel.position - panel.forward * 0.95f, panel.rotation);
                rig.Cam.Render();
                RenderTexture was = RenderTexture.active;
                RenderTexture.active = eye;
                var picture = new Texture2D(eye.width, eye.height, TextureFormat.RGB24, false);
                picture.ReadPixels(new Rect(0, 0, eye.width, eye.height), 0, 0);
                picture.Apply();
                RenderTexture.active = was;
                rig.Cam.targetTexture = null;
                if (Environment.GetEnvironmentVariable("CHECK_OUT") is string kept) File.WriteAllBytes(Path.Combine(kept, "letters.png"), picture.EncodeToPNG());
                Object.DestroyImmediate(picture);

                // it doesn't get through: nothing of it is lost, and they are told
                yield return Taps("Send");
                Assert.AreEqual((1, "a cat", typing, true), (sent.Count, letters.Text, Page(), Menu()));
                StringAssert.StartsWith("Not sent", text);
                goes = true;
                PointAt("Send");
                yield return Pulls(1f);
                Assert.AreEqual((2, "a cat", ""), (sent.Count, sent[1], letters.Text));
                yield return Frames(5);
                Assert.IsTrue(Menu(), "what the hand holds would go off with the pull that sent it");
                yield return Pulls(0f);
                Assert.AreEqual((2, connecting, false), (sent.Count, Page(), Menu()));

                // back, and nothing is sent; what is written is there the next time
                Field("_menu").SetValue(lobby, true);
                go.Invoke(lobby, new[] { typing });
                yield return Frames(2);
                yield return Taps("b");
                InputSystem.QueueStateEvent(pad, new UnityEngine.InputSystem.LowLevel.GamepadState().WithButton(UnityEngine.InputSystem.LowLevel.GamepadButton.East));
                yield return Frames(3);
                Assert.AreEqual((2, "b", connecting, true), (sent.Count, letters.Text, Page(), Menu()));
            }
            finally
            {
                foreach (InputAction action in actions) action.Dispose();
                InputSystem.RemoveDevice(pad);
                InputSystem.settings.editorInputBehaviorInPlayMode = focus;
                InputSystem.settings.backgroundBehavior = behind;
                Object.DestroyImmediate(eye);
            }
        }
    }
}
