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
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The button that stops and undoes (#83, #84), in the whole app: the menu button of a left controller, and the keys, with no server there.</summary>
    public sealed class HaltTests
    {
        const string Layout = "ImagineTestController";

        GameObject _holder;
        ImagineApp _app;
        FakeServer _server;
        string _data, _dataBefore;
        InputDevice _left, _right;
        Keyboard _keys;
        InputSettings.EditorInputBehaviorInPlayMode _focus;
        InputSettings.BackgroundBehavior _behind;

        [SetUp]
        public void SetUp()
        {
            Sfx.Init(null);
            Time.captureDeltaTime = 1f / 72f;
            _server = new FakeServer { Auto = r => { if (r.Path != "/v1/turn") r.Answer(r.Path == "/v1/session/restore" ? 500 : 204); } };
            ImagineApp.Quiet = true;
            ImagineApp.Typing = false;
            _dataBefore = ImagineApp.DataFolder;
            _data = Path.Combine(Path.GetTempPath(), "imaginevr-halt-tests-" + Guid.NewGuid().ToString("N"));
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
            // a controller with the one button; what a Touch controller calls it in OpenXR
            InputSystem.RegisterLayout("{\"name\":\"" + Layout + "\",\"extend\":\"XRController\",\"controls\":[{\"name\":\"menu\",\"layout\":\"Button\"},{\"name\":\"thumbstickClicked\",\"layout\":\"Button\"}]}");
            _left = InputSystem.AddDevice(Layout);
            InputSystem.SetDeviceUsage(_left, UnityEngine.InputSystem.CommonUsages.LeftHand);
            _right = InputSystem.AddDevice(Layout);
            InputSystem.SetDeviceUsage(_right, UnityEngine.InputSystem.CommonUsages.RightHand);
            _keys = InputSystem.AddDevice<Keyboard>();
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            foreach (InputDevice device in new[] { _left, _right, _keys }) if (device != null) InputSystem.RemoveDevice(device);
            InputSystem.RemoveLayout(Layout);
            InputSystem.settings.editorInputBehaviorInPlayMode = _focus;
            InputSystem.settings.backgroundBehavior = _behind;
            Object.DestroyImmediate(_holder);
            ImagineApp.DataFolder = _dataBefore;
            if (Directory.Exists(_data)) Directory.Delete(_data, true);
            ImagineApp.Quiet = false;
            ImagineApp.Typing = false;
            _server.Dispose();
        }

        static IEnumerator Until(Func<bool> met, string what)
        {
            float end = Time.realtimeSinceStartup + 10f;
            while (!met())
            {
                Assert.Less(Time.realtimeSinceStartup, end, "waited too long for " + what);
                yield return null;
            }
        }

        static IEnumerator Seconds(float seconds) { for (float end = Time.unscaledTime + seconds; Time.unscaledTime < end;) yield return null; }

        static void Set(ButtonControl button, bool down)
        {
            using (StateEvent.From(button.device, out InputEventPtr change))
            {
                button.WriteValueIntoEvent(down ? 1f : 0f, change);
                InputSystem.QueueEvent(change);
            }
        }

        ButtonControl Button(string which) => which == "menu" ? (ButtonControl)_left["menu"] : which == "right menu" ? (ButtonControl)_right["menu"] : which == "left stick" ? (ButtonControl)_left["thumbstickClicked"] : which == "E" ? _keys[Key.E] : _keys[which == "Esc" ? Key.Escape : which == "B" ? Key.B : which == "Y" ? Key.Y : Key.U];

        IEnumerator Tap(string which)
        {
            Set(Button(which), true);
            yield return null;
            yield return null;
            Set(Button(which), false);
            yield return null;
            yield return null;
        }

        TextMeshPro Named(string name) => _app.Terminal.GetComponentsInChildren<TextMeshPro>(true).First(t => t.name == name);
        string Says(string name) => Regex.Replace(Named(name).text, "<[^>]*>", "");
        static float Wide(TextMeshPro text) => text.GetPreferredValues(text.text).x;
        bool There(string id) => _app.World.Objects.Get(id) != null && !_app.World.Objects.Get(id).Removing;
        static string Rock(string id, float x) => "{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"rock\",\"at\":[" + x + ",0,8]}\n";
        List<FakeServer.Request> Turns => _server.To("/v1/turn");

        IEnumerator Built(string id, float x)
        {
            _app.Conductor.SubmitScript(Rock(id, x), "a rock called " + id);
            yield return Until(() => !_app.Conductor.Busy, id);
            Assert.IsTrue(There(id));
        }

        [UnityTest]
        public IEnumerator PressedItStopsAndHeldItUndoes([Values("menu", "Esc")] string button)
        {
            yield return null;
            yield return Built("a", 0f);
            int turns = Turns.Count;
            _app.Conductor.SubmitText("a city");
            yield return Until(() => Turns.Count == turns + 1, "the turn");
            Turns[turns].Send(Rock("b", 3f));
            yield return Until(() => There("b"), "the first of it");
            yield return Seconds(0.4f);
            StringAssert.Contains("Esc stops", Says("Hint"));
            Assert.LessOrEqual(Wide(Named("Status")) + Wide(Named("Hint")), 1.44f, "the status line");

            yield return Tap("right menu");
            Assert.IsTrue(_app.Conductor.Busy, "that button is the headset's own");
            _app.Client.Settings.ServerUrl = "http://127.0.0.1:1";      // from here on there is nobody to ask
            yield return Tap(button);
            Assert.IsFalse(_app.Conductor.Busy);
            Assert.IsTrue(There("a") && There("b"), "a press undoes nothing");
            yield return null;
            StringAssert.Contains("Stopped", Says("Status"));
            StringAssert.DoesNotContain("stops", Says("Hint"));
            yield return Seconds(3f);
            StringAssert.DoesNotContain("Stopped", Says("Status"));

            // a press with nothing to stop says what holding it would do
            yield return Tap(button);
            yield return null;
            StringAssert.Contains("Nothing to stop. Hold to undo", Says("Status"));
            Assert.LessOrEqual(Wide(Named("Status")) + Wide(Named("Hint")), 1.44f, "the status line");
            Assert.IsTrue(There("b"));

            // let go of too soon
            Set(Button(button), true);
            yield return Seconds(1f);
            StringAssert.Contains("Keep holding to undo", Says("Status"));
            Assert.LessOrEqual(Wide(Named("Status")) + Wide(Named("Hint")), 1.44f, "the status line");
            Set(Button(button), false);
            yield return Seconds(1.5f);
            Assert.IsTrue(There("b"));
            StringAssert.DoesNotContain("Keep holding", Says("Status"));

            Set(Button(button), true);
            yield return Until(() => !There("b"), "the undoing");
            yield return Until(() => !_app.Saves.Loading, "the place");
            Assert.IsTrue(There("a"));
            yield return null;
            yield return null;
            StringAssert.Contains("Undone", Says("Status"));
            yield return Seconds(2f);       // held on to: once is enough
            Assert.IsTrue(There("a"));
            Set(Button(button), false);
            yield return Seconds(3f);
            StringAssert.DoesNotContain("Undone", Says("Status"));
        }

        [UnityTest]
        public IEnumerator HeldFromTheStartItStopsAndTakesBackWhatWasStopped()
        {
            yield return null;
            yield return Built("a", 0f);
            int turns = Turns.Count;
            _app.Conductor.SubmitText("a city");
            yield return Until(() => Turns.Count == turns + 1, "the turn");
            Turns[turns].Send(Rock("b", 3f));
            yield return Until(() => There("b"), "the first of it");
            Set(Button("menu"), true);
            yield return null;
            yield return null;
            Assert.IsFalse(_app.Conductor.Busy, "at once");
            yield return Until(() => !There("b") && !_app.Saves.Loading, "the undoing");
            Assert.IsTrue(There("a"));
        }

        /// <summary>The status line says what is so again, and the button does what it did.</summary>
        IEnumerator StatusIsGivenBack()
        {
            yield return Seconds(3f);
            string says = Says("Status");
            foreach (string mine in new[] { "Stopped", "Undo", "undo", "Nothing" }) StringAssert.DoesNotContain(mine, says);
            _app.Terminal.SetState(TerminalState.Listening);
            yield return null;
            yield return null;
            Assert.AreNotEqual(says, Says("Status"), "and changes with the state");
            _app.Terminal.SetState(TerminalState.Ready);
            yield return null;
        }

        [UnityTest]
        public IEnumerator WhateverItIsStoppedInTheMiddleOfTheStatusLineIsGivenBack([Values("text box", "text box in the middle of a hold", "loading", "held while loading", "started over while undoing")] string what)
        {
            yield return null;
            yield return Built("a", 0f);
            if (what.Contains("loading"))
            {
                Assert.IsTrue(_app.Saves.Save("home"));
                _app.Saves.Flush();
                for (int i = 0; i < 12; i++) yield return Built("more_" + i, 3f + i);
                _app.Conductor.SubmitScript("{\"op\":\"saves\",\"act\":\"load\",\"name\":\"home\"}", "take me home");
                yield return Until(() => _app.Saves.Loading, "the load");
                Assert.IsTrue(_app.Conductor.Busy, "precondition");
                Set(Button("menu"), true);
                yield return null;
                yield return null;
                Assert.IsFalse(_app.Conductor.Busy);
                if (what == "held while loading") yield return Seconds(2f);
                Set(Button("menu"), false);
                yield return Until(() => !_app.Saves.Loading, "the place");
            }
            else if (what == "started over while undoing")
            {
                yield return Built("b", 3f);
                Assert.IsTrue(_app.Halt.Undo());
                Assert.IsTrue(_app.Saves.Loading, "precondition");
                yield return null;
                _app.World.ResetEverything(0f);
                Assert.IsFalse(_app.Saves.Loading);
            }
            else
            {
                int turns = Turns.Count;
                _app.Conductor.SubmitText("a city");
                yield return Until(() => Turns.Count == turns + 1, "the turn");
                if (what == "text box")
                {
                    ImagineApp.Typing = true;       // the box is open, and the key is not for it
                    yield return null;
                    Assert.IsTrue(_app.Halt.Stop());
                }
                else
                {
                    Set(Button("Esc"), true);
                    yield return Seconds(1f);
                    StringAssert.Contains("Keep holding to undo", Says("Status"));
                    ImagineApp.Typing = true;
                }
                Assert.IsFalse(_app.Conductor.Busy);
                yield return null;
            }
            yield return StatusIsGivenBack();
        }

        [UnityTest]
        public IEnumerator UUndoesAtOnceAndNeitherKeyDoesAnythingToSomeoneTyping()
        {
            yield return null;
            yield return Built("a", 0f);
            yield return Built("b", 3f);
            ImagineApp.Typing = true;
            yield return Tap("U");
            yield return Tap("Esc");
            Assert.IsTrue(There("b"));
            _app.Conductor.SubmitText("a city");
            yield return null;
            // the Esc that leaves the text box, which the app hears of first
            void Leave() { ImagineApp.Typing = false; }
            Set(Button("Esc"), true);
            InputSystem.onAfterUpdate += Leave;
            yield return null;
            yield return null;
            InputSystem.onAfterUpdate -= Leave;
            Assert.IsFalse(ImagineApp.Typing, "precondition");
            Set(Button("Esc"), false);
            yield return null;
            yield return null;
            Assert.IsTrue(_app.Conductor.Busy, "it left the box, and stopped nothing");
            yield return Tap("Esc");
            Assert.IsFalse(_app.Conductor.Busy);
            yield return Tap("U");
            yield return Until(() => !_app.Saves.Loading, "the place");
            Assert.IsTrue(There("a") && !There("b"));
            yield return Tap("U");
            yield return Until(() => !_app.Saves.Loading, "the dark room");
            Assert.IsFalse(There("a"));
            yield return Tap("U");
            yield return null;
            StringAssert.Contains("Nothing to undo", Says("Status"));
        }

        /// <summary>They are told that they can begin while the rest is being built: to ask what the thing in the hand does is not to stop that.</summary>
        [UnityTest]
        public IEnumerator AskingWhatIsInTheHandStopsAndUndoesNothing()
        {
            yield return null;
            yield return Built("a", 0f);
            int turns = Turns.Count;
            _app.Conductor.SubmitText("a city");
            yield return Until(() => Turns.Count == turns + 1, "the turn");
            Turns[turns].Send("{\"op\":\"give\",\"id\":\"scope\",\"asset\":\"scanner\"}\n");
            Prop Scope() => _app.World.Props.All.FirstOrDefault(p => p != null && p.GroupId == "scope");
            yield return Until(() => Scope() != null, "the scanner");
            Set(Button("E"), true);
            yield return null;
            yield return null;
            if (_app.Rig.RightGrabber.Held == null)
                typeof(Grabber).GetMethod("Grab", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(_app.Rig.RightGrabber, new object[] { Scope(), "test" });
            yield return null;
            Assert.IsNotNull(_app.Rig.RightGrabber.Held, "precondition");
            yield return Tap("left stick");
            StringAssert.Contains("scan", _app.Help.Shown(true));
            Assert.IsTrue(_app.Conductor.Busy, "it is still being built");
            yield return Seconds(0.3f);
            Assert.IsTrue(There("a"));
            Set(Button("E"), false);
            yield return null;
        }

        [UnityTest]
        public IEnumerator WhatWasUndoneIsRedoneWithYOrWithBWhileMenuIsHeld([Values("Y", "menu and B")] string how)
        {
            yield return null;
            yield return Built("a", 0f);
            yield return Built("b", 3f);
            IEnumerator Redo()
            {
                if (how == "Y") { yield return Tap("Y"); yield break; }
                Set(Button("menu"), true);
                yield return Seconds(0.7f);
                if (_app.Saves.CanRedo) StringAssert.Contains("redoes", Says("Status"), "it is said where the undoing is");
                Assert.LessOrEqual(Wide(Named("Status")) + Wide(Named("Hint")), 1.44f, "the status line");
                yield return Tap("B");
                yield return Seconds(1.5f);     // held on to: nothing is undone by it
                Set(Button("menu"), false);
                yield return null;
            }
            yield return Redo();
            yield return null;
            Assert.IsTrue(There("a") && There("b"));
            StringAssert.Contains("Nothing to redo", Says("Status"));
            yield return Tap("U");
            yield return Until(() => !_app.Saves.Loading, "the undoing");
            Assert.IsFalse(There("b"));
            yield return null;
            StringAssert.Contains("Undone. Y redoes it", Says("Status"));
            ImagineApp.Typing = true;
            yield return Tap("Y");
            Assert.IsFalse(_app.Saves.Loading, "that was a letter");
            ImagineApp.Typing = false;
            yield return null;
            yield return Redo();
            yield return Until(() => !_app.Saves.Loading, "the redoing");
            Assert.IsTrue(There("a") && There("b"));
            Assert.IsFalse(_app.Saves.CanRedo);

            yield return Tap("U");
            yield return Until(() => !_app.Saves.Loading, "the undoing");
            Assert.AreEqual("1,1", _app.Client.History());
            _app.BackToDark();      // for the next person, who is to have nothing of it
            Assert.AreEqual("0,0", _app.Client.History());
            Assert.AreEqual(0, _app.Saves.BytesHeld);
        }
    }
}
