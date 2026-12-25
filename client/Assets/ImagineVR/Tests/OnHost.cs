using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The Mac app as somebody opens it: a mouse, a keyboard, a clock that only the test moves, and no service but one that the test plays.</summary>
    public abstract class OnHost
    {
        protected HostApp _host;
        protected double _time;
        protected int _quits;
        protected string _data, _dataBefore;
        Func<HostService> _madeBefore;
        protected Keyboard _keys;
        protected Mouse _mouse;
        InputSettings.EditorInputBehaviorInPlayMode _focus;
        InputSettings.BackgroundBehavior _behind;
        Func<bool> _macBefore;
        Func<string> _clipboardBefore;
        /// <summary>What somebody has copied. The clipboard of whoever runs the tests is not looked at.</summary>
        protected string _copied = "";

        [SetUp]
        public void SetUp()
        {
            _dataBefore = ImagineApp.DataFolder;
            _data = Path.Combine(Path.GetTempPath(), "imaginevr-host-tests-" + Guid.NewGuid().ToString("N"));
            ImagineApp.DataFolder = _data;
            _macBefore = HostSettings.Mac;
            HostSettings.Mac = () => false;
            _madeBefore = HostApp.Made;
            _clipboardBefore = HostField.Clipboard;
            HostField.Clipboard = () => _copied;
            _copied = "";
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
            HostField.Clipboard = _clipboardBefore;
            ImagineApp.DataFolder = _dataBefore;
            if (Directory.Exists(_data)) Directory.Delete(_data, true);
        }

        protected string SettingsFile => Path.Combine(_data, "host.json");

        protected void Settled(string json)
        {
            Directory.CreateDirectory(_data);
            File.WriteAllText(SettingsFile, json);
        }

        /// <summary>The app as somebody opens it, with a clock that only the test moves.</summary>
        protected IEnumerator Open(IReadiness readiness = null)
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

        protected IEnumerator OpenAtHome(IReadiness readiness = null)
        {
            yield return Open(readiness);
            _time = Opening.Longest;
            yield return Frames(3);
            Assert.IsFalse(_host.IsOpening);
        }

        protected void Close()
        {
            if (_host == null) return;
            RenderTexture window = _host.Camera.targetTexture;
            _host.Camera.targetTexture = null;
            Object.DestroyImmediate(_host.gameObject);
            if (window != null) Object.DestroyImmediate(window);
        }

        protected static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        protected IEnumerator Hold(params Key[] down)
        {
            InputSystem.QueueStateEvent(_keys, new KeyboardState(down));
            yield return Frames(2);
        }

        protected IEnumerator Press(params Key[] down)
        {
            yield return Hold(down);
            yield return Hold();
        }

        protected IEnumerator Mouse(HostButton over, bool down)
        {
            var rect = (RectTransform)over.transform;
            var state = new MouseState { position = _host.Camera.WorldToScreenPoint(rect.TransformPoint(rect.rect.center)) };
            InputSystem.QueueStateEvent(_mouse, state.WithButton(MouseButton.Left, down));
            yield return Frames(2);
        }

        protected HostScreens Screens => _host.Screens;
        protected HostButton Button(string label) => Screens.Order.Single(b => b.name == label);
        protected static string Plain(string rich) => Regex.Replace(rich, "<[^>]*>", "");

        /// <summary>Everything that can be read on the page.</summary>
        protected string Read() => string.Join("\n", _host.GetComponentsInChildren<TextMeshProUGUI>().Where(t => t.canvasRenderer.GetInheritedAlpha() * t.alpha > 0.5f && t.enabled).Select(t => Plain(t.text)));

        protected static Rect On(Camera camera, RectTransform rect)
        {
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            Vector2 low = camera.WorldToScreenPoint(corners[0]), high = camera.WorldToScreenPoint(corners[2]);
            return new Rect(low, high - low);
        }

        /// <summary>Where its letters are, which is less than the room that they have.</summary>
        static Rect Written(Camera camera, TextMeshProUGUI text)
        {
            Bounds all = text.textBounds;
            Vector2 low = camera.WorldToScreenPoint(text.transform.TransformPoint(all.min)), high = camera.WorldToScreenPoint(text.transform.TransformPoint(all.max));
            return new Rect(low, high - low);
        }

        /// <summary>Letters as the system sends them, whatever keys they were made with.</summary>
        protected IEnumerator Type(string text)
        {
            foreach (char letter in text) InputSystem.QueueTextEvent(_keys, letter);
            yield return Frames(2);
        }

        /// <summary>Time goes on until it is so.</summary>
        protected IEnumerator Until(Func<bool> so, string what) => PlayedService.Until(() => { _time += 0.05; return so(); }, what);
        protected IEnumerator UntilRead(string pattern) => Until(() => Regex.IsMatch(Read(), "(?s)" + pattern), "never read: " + pattern);

        /// <summary>Everything on the page is in the window, in one piece, and on top of nothing.</summary>
        protected void Whole(string where)
        {
            var window = new Rect(-0.5f, -0.5f, _host.Camera.pixelWidth + 1f, _host.Camera.pixelHeight + 1f);
            var taken = new List<(string Name, Rect At)>();
            foreach (HostButton button in Screens.Order)
            {
                Rect at = On(_host.Camera, (RectTransform)button.transform);
                Assert.IsTrue(window.Contains(at.min) && window.Contains(at.max), where + button.name + " is at " + at);
                foreach (var each in taken) Assert.IsFalse(each.At.Overlaps(at), where + button.name + " is on top of " + each.Name);
                taken.Add((button.name, at));
            }
            Box sheet = _host.GetComponentsInChildren<Box>().SingleOrDefault(box => box.name == "Sheet");
            if (sheet != null)
                foreach (TextMeshProUGUI text in _host.GetComponentsInChildren<TextMeshProUGUI>())
                    if (text.enabled && text.text != "" && !text.transform.IsChildOf(sheet.transform)) Assert.IsFalse(On(_host.Camera, sheet.rectTransform).Overlaps(Written(_host.Camera, text)), where + "the page goes over " + text.text);
            var words = new List<(string Name, Rect At)>();
            foreach (TextMeshProUGUI text in _host.GetComponentsInChildren<TextMeshProUGUI>())
            {
                if (text.GetComponentInParent<HostList>() != null || text.text == "" || !text.enabled) continue;       // (which cuts off its own)
                text.ForceMeshUpdate();
                Rect at = Written(_host.Camera, text);
                Assert.IsTrue(window.Contains(at.min) && window.Contains(at.max), where + text.text + " is at " + at);
                if (text.name != "Message" && text.name != "Their goal") Assert.IsFalse(text.isTextTruncated, where + "not all of it is there: " + text.text);
                else Assert.LessOrEqual(text.textInfo.lineCount, 4, where + "a long message is four lines, and dots");
                if (text.GetComponentInParent<HostButton>() != null) continue;
                foreach (var each in taken) Assert.IsFalse(each.At.Overlaps(at), where + text.text + " is behind " + each.Name);
                foreach (var each in words) Assert.IsFalse(each.At.Overlaps(at), where + text.text + " is on top of " + each.Name);
                Rect inner = new Rect(at.x + 1f, at.y + 1f, at.width - 2f, at.height - 2f);
                words.Add((text.text, inner));
            }
        }
    }
}
