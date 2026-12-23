using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The whole app as someone at a desktop has it: a keyboard, and a server whose turns the test answers.</summary>
    public abstract class InApp
    {
        protected const string Done = "{\"op\":\"done\",\"outcome\":\"talked\"}\n";

        protected ImagineApp _app;
        protected FakeServer _server;
        protected Keyboard _keys;
        GameObject _holder;
        string _data, _dataBefore;
        InputSettings.EditorInputBehaviorInPlayMode _focus;
        InputSettings.BackgroundBehavior _behind;

        [SetUp]
        public void OpenApp()
        {
            Sfx.Init(null);      // kept outside the app, which is destroyed after each test
            _server = new FakeServer { Auto = r => { if (r.Path != "/v1/turn") r.Answer(204); } };
            ImagineApp.Quiet = true;
            ImagineApp.Typing = false;
            _dataBefore = ImagineApp.DataFolder;
            _data = Path.Combine(Path.GetTempPath(), "imaginevr-app-tests-" + Guid.NewGuid().ToString("N"));
            ImagineApp.DataFolder = _data;
            _holder = new GameObject("App");
            _app = _holder.AddComponent<ImagineApp>();
            StringAssert.StartsWith(_data, SessionLog.Path);
            _app.Client.Settings.ServerUrl = _server.Url;
            _app.Conductor.Pace = 0f;
            // no window has the focus in a test run, and a keyboard is off without it
            _focus = InputSystem.settings.editorInputBehaviorInPlayMode;
            _behind = InputSystem.settings.backgroundBehavior;
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            _keys = InputSystem.AddDevice<Keyboard>();
        }

        [TearDown]
        public void CloseApp()
        {
            InputSystem.RemoveDevice(_keys);
            InputSystem.settings.editorInputBehaviorInPlayMode = _focus;
            InputSystem.settings.backgroundBehavior = _behind;
            Object.DestroyImmediate(_holder);
            Library.ForgetMade();
            ImagineApp.DataFolder = _dataBefore;
            if (Directory.Exists(_data)) Directory.Delete(_data, true);
            ImagineApp.Quiet = false;
            ImagineApp.Typing = false;
            _server.Dispose();
        }

        protected List<FakeServer.Request> Turns => _server.To("/v1/turn");

        protected static IEnumerator Until(Func<bool> met, string what)
        {
            float end = Time.realtimeSinceStartup + 10f;
            while (!met())
            {
                Assert.Less(Time.realtimeSinceStartup, end, "waited too long for " + what);
                yield return null;
            }
        }

        protected static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        /// <summary>The keys that are down from the next frame on, and no others.</summary>
        protected IEnumerator Keys(params Key[] down)
        {
            InputSystem.QueueStateEvent(_keys, new KeyboardState(down));
            yield return null;
            yield return null;
        }

        protected void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _app.World.Apply(s);
        }

        protected static string Plain(string rich) => Regex.Replace(rich, "<[^>]*>", "");

        protected TextMeshPro Named(string name)
        {
            foreach (var text in _app.Terminal.GetComponentsInChildren<TextMeshPro>(true)) if (text.name == name) return text;
            Assert.Fail(name);
            return null;
        }

        /// <summary>What the rows of the terminal say, from the top down, a line each.</summary>
        protected List<string> Rows()
        {
            var rows = new List<string>();
            foreach (var row in _app.Terminal.GetComponentsInChildren<TextMeshPro>(true)) if (row.name.StartsWith("Row")) rows.Insert(0, Plain(row.text));
            return rows;
        }

        /// <summary>The same as one line, so that what was wrapped can be looked for.</summary>
        protected string Printed() => Regex.Replace(string.Join(" ", Rows()), "\\s+", " ");
    }
}
