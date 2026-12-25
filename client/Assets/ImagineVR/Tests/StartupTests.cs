using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// What a run of the app is, and what is made for it (#280, #320). The scene that ships is opened as each, and what there is
    /// afterwards is looked at: a host has nothing of a player, whatever it says of itself.
    /// </summary>
    public sealed class StartupTests
    {
        const string Main = "Assets/ImagineVR/Scenes/Main.unity";

        /// <summary>What a player's app has about it, and a host must not.</summary>
        static readonly Type[] OfAPlayer =
        {
            typeof(ImagineApp), typeof(Rig), typeof(Grabber), typeof(World), typeof(Terminal), typeof(Vehicle), typeof(TurnClient), typeof(Conductor),
            typeof(Saves), typeof(Voice), typeof(Hints), typeof(HeldHelp), typeof(VoiceTrial), typeof(Halt), typeof(ReadBack), typeof(Hud), typeof(AudioListener)
        };

        string _data, _dataBefore;
        Role _roleBefore;
        bool _behindBefore;
        Keyboard _keys;
        InputSettings.EditorInputBehaviorInPlayMode _focus;
        InputSettings.BackgroundBehavior _behind;
        readonly List<GameObject> _made = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            Sfx.Init(null);      // kept outside the app, which is destroyed after each test
            ImagineApp.Quiet = true;
            _roleBefore = Startup.Role;
            _behindBefore = Application.runInBackground;
            _dataBefore = ImagineApp.DataFolder;
            _data = Path.Combine(Path.GetTempPath(), "imaginevr-startup-tests-" + Guid.NewGuid().ToString("N"));
            ImagineApp.DataFolder = _data;
            _focus = InputSystem.settings.editorInputBehaviorInPlayMode;
            _behind = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            _keys = InputSystem.AddDevice<Keyboard>();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject each in _made) if (each != null) Object.DestroyImmediate(each);
            _made.Clear();
            InputSystem.RemoveDevice(_keys);
            InputSystem.settings.editorInputBehaviorInPlayMode = _focus;
            InputSystem.settings.backgroundBehavior = _behind;
            Library.ForgetMade();
            Application.runInBackground = _behindBefore;
            Startup.Role = _roleBefore;
            ImagineApp.DataFolder = _dataBefore;
            ImagineApp.Quiet = false;
            if (Directory.Exists(_data)) Directory.Delete(_data, true);
        }

        [Test]
        public void OnlyAnAndroidBetaStartsWithThePairingLobby()
        {
            string[] args = Array.Empty<string>();
            Assert.AreEqual(Role.QuestLobby, Startup.Of(RuntimePlatform.Android, false, args, beta: true));
            Assert.AreEqual(Role.Player, Startup.Of(RuntimePlatform.Android, false, args));
            Assert.AreEqual(Role.Host, Startup.Of(RuntimePlatform.OSXPlayer, false, args, beta: true));
            Assert.AreEqual(Role.Pictures, Startup.Of(RuntimePlatform.Android, true, args, beta: true));
        }

        /// <summary>The scene of the build, opened as this, and what is in it moved here so that it goes after the test.</summary>
        IEnumerator Opened(Role role)
        {
            Startup.Role = role;
            yield return SceneManager.LoadSceneAsync(Main, LoadSceneMode.Additive);
            Scene scene = SceneManager.GetSceneByPath(Main);
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                _made.Add(root);
                SceneManager.MoveGameObjectToScene(root, SceneManager.GetActiveScene());
            }
            yield return SceneManager.UnloadSceneAsync(scene);
            for (int i = 0; i < 5; i++) yield return null;
        }

        static int Count(Type type) => Object.FindObjectsByType(type, FindObjectsInactive.Include, FindObjectsSortMode.None).Length;

        static string There() => string.Join(", ", OfAPlayer.Where(type => Count(type) > 0).Select(type => type.Name));

        static HashSet<InputAction> Bound() => new HashSet<InputAction>(InputSystem.ListEnabledActions());

        IEnumerator Press(string path)
        {
            Assert.IsTrue(Enum.TryParse(path.Substring(path.IndexOf('/') + 1), true, out Key key), path);
            InputSystem.QueueStateEvent(_keys, new KeyboardState(key));
            yield return null;
            yield return null;
            InputSystem.QueueStateEvent(_keys, new KeyboardState());
            yield return null;
        }

        [Test]
        public void OnlyTheMacAppThatSomebodyOpensIsTheHost()
        {
            string[] none = { "/Applications/ImagineVR.app/Contents/MacOS/ImagineVR" }, asked = { none[0], Startup.AsPlayer };
            Assert.AreEqual(Role.Host, Startup.Of(RuntimePlatform.OSXPlayer, false, none));
            Assert.AreEqual(Role.Player, Startup.Of(RuntimePlatform.OSXPlayer, false, asked), "asked for by a developer");
            foreach (RuntimePlatform platform in new[] { RuntimePlatform.Android, RuntimePlatform.OSXEditor, RuntimePlatform.WindowsEditor, RuntimePlatform.WindowsPlayer })
                Assert.AreEqual(Role.Player, Startup.Of(platform, false, none), platform.ToString());
            foreach (RuntimePlatform platform in new[] { RuntimePlatform.OSXPlayer, RuntimePlatform.OSXEditor, RuntimePlatform.WindowsPlayer })
                foreach (string[] line in new[] { none, asked }) Assert.AreEqual(Role.Pictures, Startup.Of(platform, true, line), platform.ToString());
        }

        [UnityTest]
        public IEnumerator AHostHasNothingOfAPlayer()
        {
            HashSet<InputAction> before = Bound();
            int sounds = Count(typeof(AudioSource));
            yield return Opened(Role.Host);
            Assert.AreEqual(1, Count(typeof(HostApp)));
            Assert.AreEqual(sounds, Count(typeof(AudioSource)));
            Assert.AreEqual("", There());
            Assert.IsNull(ImagineApp.Instance);
            Assert.IsEmpty(Microphone.devices.Where(Microphone.IsRecording), "nothing listens");
            Assert.IsFalse(Directory.Exists(_data), "nothing was saved, logged or preferred");

            // every key that a developer plays with, one after the other: none is bound but what the host's own screens go by
            string[] own = Bound().Except(before).Select(action => action.actionMap.name).Distinct().ToArray();
            CollectionAssert.AreEqual(new[] { "Host" }, own);
            foreach (InputAction action in Bound().Except(before))
                foreach (InputBinding binding in action.bindings)
                    if (!binding.isComposite) StringAssert.IsMatch("^<Mouse>/(position|leftButton|scroll)$|^<Keyboard>/(enter|numpadEnter|space|escape|tab|shift|(up|down|left|right)Arrow)$", binding.path);
            foreach (FieldInfo field in typeof(ImagineVR.Controls).GetFields(BindingFlags.Static | BindingFlags.Public))
                if (field.GetValue(null) is Control control && control.Desktop != null && control.Desktop.StartsWith("<Keyboard>")) yield return Press(control.Desktop);
            foreach (string key in new[] { "w", "a", "s", "d", "f", "1", "leftShift" }) yield return Press("<Keyboard>/" + (key == "1" ? "digit1" : key));
            Assert.AreEqual("", There());
            Assert.IsFalse(Directory.Exists(_data));
        }

        [UnityTest]
        public IEnumerator APlayerIsAsItWas()
        {
            Application.runInBackground = false;        // as the project has it; a test run turns it on
            yield return Opened(Role.Player);
            Assert.AreEqual(string.Join(", ", OfAPlayer.Select(type => type.Name)), There());
            Assert.AreEqual(0, Count(typeof(HostApp)));
            Assert.AreEqual(0, Count(typeof(EventSystem)));
            Assert.IsNotNull(ImagineApp.Instance);
            Assert.IsFalse(Application.runInBackground, "only a host goes on behind other windows");
            Assert.IsTrue(Directory.Exists(Path.Combine(_data, "logs")));
        }

        sealed class Steps : MonoBehaviour
        {
            public int Taken;
            void FixedUpdate() { Taken++; }
        }

        [UnityTest]
        public IEnumerator AHostGoesOnBehindOtherWindowsAndDoesNotMakeUpForWhatItMissed()
        {
            Application.runInBackground = false;
            float longest = Time.maximumDeltaTime;
            yield return Opened(Role.Host);
            Assert.IsTrue(Application.runInBackground);
            Steps steps = _made[0].AddComponent<Steps>();
            yield return null;
            int before = steps.Taken;
            Thread.Sleep(1500);      // the Mac slept, or the window was not looked at
            yield return null;
            yield return null;
            Assert.LessOrEqual(steps.Taken - before, 6, "steps of physics in the two frames after it");
            Object.DestroyImmediate(_made[0]);
            Assert.IsFalse(Application.runInBackground, "and it is only the host's");
            Assert.AreEqual(longest, Time.maximumDeltaTime);
        }

        [UnityTest]
        public IEnumerator OpenedAndClosedTenTimesItLeavesNothingBehind()
        {
            int[] Left() => new[] { Bound().Count, Count(typeof(Camera)), Count(typeof(EventSystem)), Count(typeof(BaseInputModule)), Count(typeof(AudioListener)), Count(typeof(Canvas)),
                Count(typeof(MonoBehaviour)), Resources.FindObjectsOfTypeAll<InputActionAsset>().Length, Resources.FindObjectsOfTypeAll<InputActionReference>().Length };
            int[] before = null, open = null;
            for (int i = 0; i < 10; i++)
            {
                if (i == 1) before = Left();        // the first time brings what is kept for good, such as the font
                var go = new GameObject("Host");
                _made.Add(go);
                HostApp host = go.AddComponent<HostApp>();
                yield return null;
                foreach (HostPage page in new[] { HostPage.Settings, HostPage.Help, HostPage.Hosting, HostPage.Builder, HostPage.Speech, HostPage.Choices, HostPage.Models, HostPage.Spending, HostPage.Review, HostPage.Feedback, HostPage.Export, HostPage.Watch, HostPage.Home }) { host.Screens.Go(page); yield return null; }
                int[] now = Left();
                if (i == 1) open = now;
                if (i > 1) CollectionAssert.AreEqual(open, now, "open for the " + (i + 1) + "th time");
                Assert.AreEqual(1, Count(typeof(EventSystem)));
                Assert.AreEqual(1, MacSystem.GoingOn, "the Mac is told not to slow it down");
                Object.Destroy(go);
                yield return null;
                yield return null;
            }
            CollectionAssert.AreEqual(before, Left());
            Assert.AreEqual(0, MacSystem.GoingOn);
        }

        [UnityTest]
        public IEnumerator APlayerOpenedAndClosedTenTimesListensToNothingAfterwards()
        {
            HashSet<InputAction> before = Bound();
            int[] open = null;
            for (int i = 0; i < 10; i++)
            {
                yield return Opened(Role.Player);
                int[] now = { Bound().Count(action => !before.Contains(action)), Count(typeof(Camera)), Count(typeof(AudioListener)) };
                Assert.Greater(now[0], 20, "it has all that it is played with");
                if (i == 0) open = now;
                CollectionAssert.AreEqual(open, now, "open for the " + (i + 1) + "th time");
                foreach (GameObject each in _made) if (each != null) Object.Destroy(each);
                _made.Clear();
                yield return null;
                yield return null;
                Assert.IsEmpty(Bound().Where(action => !before.Contains(action)).Select(action => action.name), "closed for the " + (i + 1) + "th time");
            }
        }
    }
}
