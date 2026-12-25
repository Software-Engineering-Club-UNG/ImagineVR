using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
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

        [UnityTest]
        public IEnumerator WorstCaseLobbyPausePrivacyAndSavesMenusNeverExceedEightRows()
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
                Assert.LessOrEqual(pauseLabels.Length, 8, "Pause menu exceeded 8 rows: " + string.Join(", ", pauseLabels));
                CollectionAssert.Contains(pauseLabels, "Disconnect");
                CollectionAssert.Contains(pauseLabels, "Return to Host only");
                CollectionAssert.Contains(pauseLabels, "Watching & privacy");
                CollectionAssert.Contains(pauseLabels, "Saves");

                // Worst-case Privacy subpage
                fPage.SetValue(lobby, pagePrivacy);
                fPrivacyFrom.SetValue(lobby, pageConnecting);
                options.Clear();
                mChoices.Invoke(lobby, new object[] { null, null });
                string[] privacyLabels = Labels();
                Assert.LessOrEqual(privacyLabels.Length, 8, "Privacy exceeded 8 rows: " + string.Join(", ", privacyLabels));
                CollectionAssert.Contains(privacyLabels, "Delete session research");
                Assert.IsFalse(privacyLabels.Any(each => each.StartsWith("Help") || each.StartsWith("Mischief")), "nothing on the Mac uses that leave yet");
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
    }
}
