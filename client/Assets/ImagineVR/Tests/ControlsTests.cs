using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// What the app says a control does, it does (#298): each thing that is said is done, on the control that has that name in
    /// the hand or on the desk, and what comes of it is what was said. Changing a control, or what is done with it, and not
    /// what is said of it fails here.
    /// </summary>
    public sealed class ControlsTests : InApp
    {
        const string Layout = "ImagineTaughtController";
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        InputDevice _left, _right;
        Mouse _mouse;
        bool _xr;

        [SetUp]
        public void Hands()
        {
            string Is(string name, string layout) => "{\"name\":\"" + name + "\",\"layout\":\"" + layout + "\"}";
            InputSystem.RegisterLayout("{\"name\":\"" + Layout + "\",\"extend\":\"XRController\",\"controls\":[" + string.Join(",",
                Is("primaryButton", "Button"), Is("secondaryButton", "Button"), Is("menu", "Button"), Is("thumbstickClicked", "Button"),
                Is("grip", "Axis"), Is("trigger", "Axis"), Is("thumbstick", "Vector2")) + "]}");
            _left = InputSystem.AddDevice(Layout);
            InputSystem.SetDeviceUsage(_left, UnityEngine.InputSystem.CommonUsages.LeftHand);
            _right = InputSystem.AddDevice(Layout);
            InputSystem.SetDeviceUsage(_right, UnityEngine.InputSystem.CommonUsages.RightHand);
            _mouse = InputSystem.AddDevice<Mouse>();
            _app.Voice.enabled = false;     // no test listens to the room
        }

        [TearDown]
        public void NoHands()
        {
            foreach (InputDevice device in new InputDevice[] { _left, _right, _mouse }) InputSystem.RemoveDevice(device);
            InputSystem.RemoveLayout(Layout);
        }

        /// <summary>From here they wear a headset, or sit at a desk.</summary>
        void Sit(bool xr)
        {
            _xr = xr;
            if (!xr) return;
            _app.Rig.enabled = false;      // it would see that there is none
            typeof(Rig).GetField("<XrActive>k__BackingField", Hidden).SetValue(_app.Rig, true);
            Put(_left, new Vector3(-0.3f, 1.2f, 0.4f));
            Put(_right, new Vector3(0.3f, 1.2f, 0.4f));
        }

        void Put(InputDevice controller, Vector3 at)
        {
            Set(controller["devicePosition"], at);
            (controller == _right ? _app.Rig.RightHand : _app.Rig.LeftHand).localPosition = at;
        }

        // ------------------------------------------------------------------ what is under the fingers

        static void Set<T>(InputControl control, T value) where T : struct
        {
            using (StateEvent.From(control.device, out InputEventPtr change))
            {
                ((InputControl<T>)control).WriteValueIntoEvent(value, change);
                InputSystem.QueueEvent(change);
            }
        }

        /// <summary>
        /// What has this name: on a Touch controller as it is printed or known, and on a keyboard. Written out here and
        /// not asked of Controls, which could be wrong about it.
        /// </summary>
        InputControl Named(string name, bool right)
        {
            if (_xr) switch (name)
            {
                case "A": return _right["primaryButton"];
                case "B": return _right["secondaryButton"];
                case "X": return _left["primaryButton"];
                case "Y": return _left["secondaryButton"];
                case "menu": return _left["menu"];
                case "grip": return (right ? _right : _left)["grip"];
                case "trigger": return (right ? _right : _left)["trigger"];
                case "right trigger": return _right["trigger"];
                case "left trigger": return _left["trigger"];
                case "left stick": return _left["thumbstickClicked"];
                case "right stick": return _right["thumbstickClicked"];
            }
            else switch (name)
            {
                case "click": case "left mouse": return _mouse.leftButton;
                case "right mouse": return _mouse.rightButton;
                case "Esc": return _keys[Key.Escape];
                case "PgUp": return _keys[Key.PageUp];
                case "PgDn": return _keys[Key.PageDown];
                case "Up": return _keys[Key.UpArrow];
                case "Right": return _keys[Key.RightArrow];
                default: return _keys[(Key)Enum.Parse(typeof(Key), name)];
            }
            throw new ArgumentException("there is no " + name + " there");
        }

        IEnumerator Hold(string name, bool down, bool right = true)
        {
            Set(Named(name, right), down ? 1f : 0f);
            yield return Frames(3);
        }

        /// <summary>Does as it is told: "hold X", "click right stick", "right stick up", "menu + B", "PgUp", "release" of what is held. What is held stays so.</summary>
        IEnumerator Do(string what)
        {
            Match m;
            if ((m = Regex.Match(what, "^hold (.+)$")).Success) yield return Hold(_held = m.Groups[1].Value, true);
            else if (what == "release") { yield return Hold(_held, false); _held = null; }
            else if ((m = Regex.Match(what, "^(.+) \\+ (.+)$")).Success)
            {
                yield return Hold(m.Groups[1].Value, true);
                yield return Hold(m.Groups[2].Value, true);
                yield return Hold(m.Groups[2].Value, false);
                yield return Hold(m.Groups[1].Value, false);
            }
            else if ((m = Regex.Match(what, "^(left|right) stick up$")).Success)
            {
                Set((m.Groups[1].Value == "left" ? _left : _right)["thumbstick"], Vector2.up);
                yield return Frames(4);
                Set((m.Groups[1].Value == "left" ? _left : _right)["thumbstick"], Vector2.zero);
                yield return Frames(3);
            }
            else
            {
                string name = _xr ? Regex.Replace(what, "^click ", "") : what;
                yield return Hold(name, true);
                yield return Hold(name, false);
            }
        }
        string _held;

        IEnumerator LetGo() { if (_held != null) yield return Do("release"); }

        // ------------------------------------------------------------------ the welcome

        string Lesson(string does) => Controls.Welcome(_xr).SelectMany(row => row).Single(l => l.Does == does).Do;

        Prop Item(string id) => _app.World.Props.All.Single(p => p != null && p.GroupId == id);

        /// <summary>A lamp within reach of that hand, which is on it.</summary>
        IEnumerator Reach(bool right)
        {
            Play("{\"op\":\"give\",\"id\":\"lamp\",\"asset\":\"tactical_flashlight\"}");
            yield return Frames(3);
            Item("lamp").Floating = false;      // it stays where it is put
            Item("lamp").Body.isKinematic = true;
            Item("lamp").transform.position = Item("lamp").Body.position = (right ? _app.Rig.RightHand : _app.Rig.LeftHand).position;
            Physics.SyncTransforms();
            yield return Frames(2);
        }

        IEnumerator Built(string id)
        {
            int before = Turns.Count;
            _app.Conductor.SubmitText("a crate");
            yield return Until(() => Turns.Count == before + 1, "the request");
            Turns[before].Answer(200, "{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"crate\",\"at\":[3,0,3]}\n{\"op\":\"done\",\"outcome\":\"built\"}\n");
            yield return Until(() => !_app.Conductor.Busy, "the building of it");
            Assert.IsTrue(Stands(id));
        }

        bool Stands(string id) => _app.World.Objects.Get(id) != null;

        IEnumerator Taught(string does)
        {
            string how = Lesson(does), why = "\"" + how + "\" " + does;
            Grabber hand = _app.Rig.RightGrabber;
            switch (does)
            {
                case "and speak": case "to speak":
                    yield return Do(how);
                    Assert.IsTrue(_app.Rig.TalkHeld, why);
                    yield return LetGo();
                    Assert.IsFalse(_app.Rig.TalkHeld, why);
                    break;
                case "to type":
                    yield return Do(how);
                    Assert.IsTrue((bool)typeof(TypeBox).GetField("_focusField", Hidden).GetValue(_app.GetComponent<TypeBox>()), why);
                    break;
                case "to look":
                    Quaternion was = _app.Rig.Head.rotation;
                    Set(_mouse.delta, new Vector2(40f, 0f));
                    yield return Frames(2);
                    Assert.Less(Quaternion.Angle(was, _app.Rig.Head.rotation), 0.01f, "not without it");
                    yield return Do(how);
                    Set(_mouse.delta, new Vector2(40f, 0f));
                    yield return Frames(2);
                    Assert.Greater(Quaternion.Angle(was, _app.Rig.Head.rotation), 1f, why);
                    yield return LetGo();
                    break;
                case "to take":
                    yield return Reach(true);
                    Assert.IsNull(hand.Held, "touching it is not taking it");
                    yield return Do(Lesson("to use"));
                    Assert.IsNull(hand.Held, "and nor is this: " + Lesson("to use"));
                    yield return Do(how);
                    Assert.AreEqual(Item("lamp"), hand.Held, why);
                    yield return Seconds(1f);
                    Assert.AreEqual(Item("lamp"), hand.Held, why + ", for as long as it is held");
                    break;
                case "to drop":
                    if (hand.Held == null) { yield return Reach(true); yield return Do(Lesson("to take")); }
                    Assert.IsNotNull(hand.Held, "precondition");
                    yield return Do(how);
                    Assert.IsNull(hand.Held, why);
                    break;
                case "to use":
                    yield return Reach(true);
                    yield return Do(Lesson("to take"));
                    HeldItemRuntime lamp = hand.Held.GetComponent<HeldItemRuntime>();
                    bool lit = lamp.LightOn;
                    yield return Do(how);
                    Assert.AreEqual(!lit, lamp.LightOn, why);
                    Assert.IsNotNull(hand.Held, "and it is still held");
                    yield return LetGo();
                    break;
                case "says what the thing in your hand does":
                    yield return Reach(true);
                    yield return Do(Lesson("to take"));
                    Assert.IsNull(_app.Help.Shown(true), "precondition");
                    yield return Do(how);
                    StringAssert.Contains(" to turn it o", _app.Help.Shown(true), why);
                    yield return LetGo();
                    break;
                case "tries your microphone, with empty hands":
                    Assert.IsTrue(_app.Voice.enabled = _app.Rig.LeftGrabber.Held == null && _app.Rig.RightGrabber.Held == null, "precondition");
                    yield return Do(how);
                    Assert.AreEqual((TerminalState.Listening, false), (_app.Terminal.State, _app.Voice.enabled), why);
                    yield return LetGo();
                    _app.Trial.End();
                    yield return Frames(2);
                    Assert.IsTrue(_app.Voice.enabled, "nobody hears them any more");
                    _app.Voice.enabled = false;
                    break;
                case "tucks this away":
                    Assert.IsFalse(_app.Terminal.Collapsed, "precondition");
                    yield return Do(how);
                    Assert.IsTrue(_app.Terminal.Collapsed, why);
                    yield return Do(how);
                    break;
                case "recentres":
                    _app.Terminal.Carry(new Vector3(30f, 0f, 0f), 0f, Vector3.zero);
                    yield return Do(how);
                    yield return Until(() => Vector3.Distance(_app.Terminal.transform.position, _app.Rig.Head.position) < 3f, why);
                    break;
                case "starts over":
                    yield return Built("doomed");
                    yield return Do(how);
                    yield return Until(() => !Stands("doomed"), why);
                    yield return LetGo();
                    break;
                case "stops building":
                    int asked = Turns.Count;
                    _app.Conductor.SubmitText("a city");
                    yield return Until(() => Turns.Count == asked + 1, "the request");
                    Assert.IsTrue(_app.Conductor.Busy);
                    yield return Do(how);
                    yield return Until(() => !_app.Conductor.Busy, why);
                    break;
                case "undoes":
                    yield return Built("regretted");
                    yield return Do(how);
                    yield return Until(() => !Stands("regretted"), why);
                    yield return LetGo();
                    yield return Until(() => !_app.Saves.Loading, "the end of it");
                    break;
                case "redoes":
                    if (!_app.Saves.CanRedo) yield return Taught("undoes");
                    yield return Do(how);
                    yield return Until(() => Stands("regretted"), why);
                    yield return Until(() => !_app.Saves.Loading, "the end of it");
                    break;
                case "reads back": case "reads back what has gone by":
                    for (int i = 0; i < 60; i++) _app.Terminal.Note("line " + i);
                    yield return Seconds(1f);
                    Assert.IsFalse(_app.Terminal.Reading, "precondition");
                    yield return Do(how);
                    Assert.IsTrue(_app.Terminal.Reading, why);
                    _app.Terminal.Latest();
                    break;
                default: Assert.Fail("nobody tries whether " + why); break;
            }
            yield return Frames(3);
        }

        static IEnumerator Seconds(float seconds) { for (float end = Time.time + seconds; Time.time < end;) yield return null; }

        [UnityTest]
        public IEnumerator WhatTheWelcomeSaysComesOfWhatItSaysToDo([Values(false, true)] bool xr)
        {
            yield return null;
            Sit(xr);
            _app.ResetEverything("test");
            yield return Until(() => Printed().Contains(Controls.Welcome(xr).Last().Last().Does), "the welcome");
            string welcome = Printed();
            foreach (Controls.Lesson each in Controls.Welcome(xr).SelectMany(row => row)) StringAssert.Contains(each.Do + " " + each.Does, welcome);
            foreach (Controls.Lesson[] row in Controls.Welcome(xr)) Assert.LessOrEqual(string.Join(Controls.Gap, row.Select(l => l.Do + " " + l.Does)).Length + 2, _app.Terminal.Columns, "it fits its line");
            if (xr) StringAssert.Contains("hold grip to take release to drop trigger to use", welcome);

            Play("{\"op\":\"terrain\",\"type\":\"flat\"}");
            Play("{\"op\":\"sky\",\"preset\":\"noon\"}");
            foreach (Controls.Lesson each in Controls.Welcome(xr).SelectMany(row => row)) yield return Taught(each.Does);
        }

        /// <summary>In a headset a thumb that walks or drives with the stick clicks it by accident, and that is no question (#186).</summary>
        [UnityTest]
        public IEnumerator TheStickClickedWhileTheyMoveTriesNoMicrophone()
        {
            yield return null;
            Sit(true);
            string how = Lesson("tries your microphone, with empty hands");
            Vehicle vehicle = _app.World.Vehicle;
            IEnumerator Clicked(bool tries, string when)
            {
                yield return Do(how);
                Assert.AreEqual(tries ? TerminalState.Listening : TerminalState.Ready, _app.Terminal.State, when);
                _app.Trial.End();
                yield return Frames(2);
            }
            IEnumerator Pushed(float much)
            {
                Set(_left["thumbstick"], new Vector2(0f, much));
                yield return Frames(3);
                Assert.AreEqual(much, _app.Rig.MoveStick.magnitude, 0.1f, "precondition");
            }
            yield return Pushed(0.5f);
            yield return Clicked(false, "walking");
            yield return Pushed(0.2f);
            yield return Clicked(true, "a thumb that only rests there");
            yield return Pushed(0f);

            Vector3 at = _app.Rig.RightHand.position;
            Play(FormattableString.Invariant($"{{\"op\":\"spawn\",\"id\":\"wall\",\"asset\":\"cube\",\"at\":[{at.x},0,{at.z + 0.25f}],\"scale\":[2,6,0.4],\"solid\":true,\"climb\":true}}"));
            yield return Frames(3);
            yield return Hold("grip", true);
            Assert.IsTrue(vehicle.Climber.Active, "precondition: they hang by a hand");
            yield return Clicked(false, "climbing");
            yield return Hold("grip", false);
            Assert.IsFalse(vehicle.Climber.Active, "precondition");
            Play("{\"op\":\"remove\",\"id\":\"wall\"}");

            vehicle.Board(Library.FindAsset("golf_cart"), Color.white, new Vector3(9f, 0f, 4f), 40f);
            yield return Frames(3);
            Assert.IsTrue(vehicle.Riding, "precondition");
            yield return Clicked(false, "in a ride");
        }

        // ------------------------------------------------------------------ what is held

        [UnityTest]
        public IEnumerator WhatTheHelpSaysOfWhatIsHeldComesOfIt([Values(false, true)] bool xr, [Values(false, true)] bool right)
        {
            yield return null;
            Sit(xr);
            yield return Reach(right);
            Grabber hand = right ? _app.Rig.RightGrabber : _app.Rig.LeftGrabber;
            string grip = Controls.Grip(right).Name(xr);
            yield return Hold(grip, true, right);
            Assert.AreEqual(Item("lamp"), hand.Held, grip);
            HeldItemRuntime lamp = hand.Held.GetComponent<HeldItemRuntime>();
            for (int i = 0; i < 2; i++)
            {
                bool lit = lamp.LightOn;
                Match said = Regex.Match(HeldHelp.Words(hand.Held, xr, right), "^(?:Pull the (trigger)|Press (\\w+)|(Click)) to turn it (on|off)\\.\nRelease to drop or throw it\\.$");
                Assert.IsTrue(said.Success, HeldHelp.Words(hand.Held, xr, right));
                string name = said.Groups.Cast<System.Text.RegularExpressions.Group>().Skip(1).First(g => g.Success).Value;
                if (name == "Click") name = "click";
                Assert.AreEqual(lit ? "off" : "on", said.Groups[4].Value);
                yield return Hold(name, true, right);
                yield return Hold(name, false, right);
                Assert.AreEqual(!lit, lamp.LightOn, said.Value);
                yield return Seconds(0.6f);     // (it is not used twice at once)
            }
            yield return Hold(grip, false, right);
            Assert.IsNull(hand.Held, "released");

            // and what is held down goes on for as long as it is
            StringAssert.StartsWith("Hold ", Controls.Keep(xr, right));
            Assert.AreEqual(xr ? "Hold the trigger" : right ? "Hold the mouse button" : "Hold Z", Controls.Keep(xr, right));
        }

        // ------------------------------------------------------------------ what is ridden

        [UnityTest]
        public IEnumerator WhatIsSaidOfARideIsHowItGoes([Values(false, true)] bool xr, [Values("sports_car", "horse", "biplane", "helicopter", "sofa")] string asset)
        {
            yield return null;
            Sit(xr);
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"size\":\"wide\"}");
            Play("{\"op\":\"sky\",\"preset\":\"noon\"}");
            yield return Until(() => !_app.World.Terrain.Generating, "the ground");
            Vehicle ride = _app.World.Vehicle;
            Play("{\"op\":\"ride\",\"asset\":\"" + asset + "\"}");
            Assert.IsTrue(ride.Riding);
            string kind = ride.Model?.Kind, text = Plain(Hints.Riding(kind, ride.Model != null && ride.Model.Flies, xr));
            Transform rig = _app.Rig.transform;
            void Says(string phrase) => StringAssert.Contains(phrase, text, kind);
            IEnumerator Push(string stick, Vector2 way) { Set((stick == "left" ? _left : _right)["thumbstick"], way); yield return Seconds(1.2f); }

            switch (kind)
            {
                case "car": case "mount":
                    Says(xr ? "right trigger to go, left trigger to brake and back up · left stick steers" : "W to go, S to brake and back up · A D steer");
                    yield return Hold(xr ? "right trigger" : "W", true);
                    yield return Seconds(1f);
                    Assert.Greater(ride.Model.Speed, 0.5f, text);
                    float yaw = rig.eulerAngles.y;
                    if (xr) yield return Push("left", Vector2.right); else { yield return Hold("D", true); yield return Seconds(1f); }
                    Assert.Greater(Mathf.DeltaAngle(yaw, rig.eulerAngles.y), 3f, text);
                    if (xr) yield return Push("left", Vector2.zero); else yield return Hold("D", false);
                    yield return Hold(xr ? "right trigger" : "W", false);
                    yield return Hold(xr ? "left trigger" : "S", true);
                    yield return Until(() => ride.Model.Speed < -0.3f, text);
                    yield return Hold(xr ? "left trigger" : "S", false);
                    break;
                case "plane":
                    Says(xr ? "left stick up for more throttle · right stick back to climb, aside to roll" : "Up for more throttle · W to climb, A D to roll");
                    float lever = ride.Model.ThrottleLever;
                    if (xr) yield return Push("left", Vector2.up); else { yield return Hold("Up", true); yield return Seconds(1f); }
                    Assert.Greater(ride.Model.ThrottleLever, lever + 0.2f, text);
                    yield return Until(() => ride.Model.Speed > ride.Model.Top * 0.45f, "enough speed to fly");
                    if (xr) yield return Push("right", Vector2.down); else yield return Hold("W", true);
                    yield return Until(() => ride.Model.Altitude > 3f, text);
                    if (xr) yield return Push("right", Vector2.right); else { yield return Hold("W", false); yield return Hold("D", true); yield return Seconds(1f); }
                    Assert.Greater(Mathf.Abs(ride.Model.VisualRoll), 10f, text);
                    if (xr) Says("click right stick to get off, once you are down");
                    else Says("stop and hold Q to get off");
                    yield break;        // (what is up in the air is not got off)
                case "heli":
                    Says(xr ? "left stick to fly level · right stick up to climb, aside to turn" : "W A S D to fly level · Up to climb, Left Right to turn");
                    if (xr) yield return Push("right", Vector2.up); else { yield return Hold("Up", true); yield return Seconds(1f); }
                    Assert.Greater(ride.Model.Altitude, 1f, text);
                    float faced = rig.eulerAngles.y;
                    if (xr) yield return Push("right", Vector2.right); else { yield return Hold("Up", false); yield return Hold("Right", true); yield return Seconds(1f); }
                    Assert.Greater(Mathf.DeltaAngle(faced, rig.eulerAngles.y), 5f, text);
                    if (xr) { yield return Push("right", Vector2.zero); yield return Push("left", Vector2.up); } else { yield return Hold("Right", false); yield return Hold("W", true); yield return Seconds(1f); }
                    Assert.Greater(ride.Model.Speed, 0.5f, text);
                    yield break;
                default:
                    Says(xr ? "left stick to drive and strafe · right stick turns 45°" : "W A S D to drive and strafe");
                    Vector3 from = rig.position;
                    if (xr) yield return Push("left", Vector2.up); else { yield return Hold("W", true); yield return Seconds(1f); }
                    Assert.Greater(Vector3.Distance(from, rig.position), 0.5f, text);
                    if (xr) yield return Push("left", Vector2.zero); else yield return Hold("W", false);
                    if (!xr) break;
                    float before = rig.eulerAngles.y;
                    yield return Push("right", Vector2.right);
                    Assert.AreEqual(45f, Mathf.DeltaAngle(before, rig.eulerAngles.y), 1f, text);
                    yield return Push("right", Vector2.zero);
                    break;
            }
            Says(xr ? "click right stick to get off" : "hold Q to get off");
            yield return Until(() => ride.Speed < 1f && (ride.Model == null || Mathf.Abs(ride.Model.Speed) < 1f), "it to stand still");
            yield return Hold(xr ? "right stick" : "Q", true);
            yield return Until(() => !ride.Riding, text);
            yield return Hold(xr ? "right stick" : "Q", false);
        }

        // ------------------------------------------------------------------ and nowhere else

        /// <summary>A control is named in Controls and nowhere else, so that no text goes on saying what it was called before.</summary>
        [Test]
        public void NoOtherTextNamesAControlByItself()
        {
            var name = new Regex(@"\b([Tt]rigger|[Gg]rip|[Tt]humbstick|[Ll]eft stick|[Rr]ight stick|Esc|PgUp|PgDn|Space|Enter|F12|(left |right )mouse|mouse (button|to))\b|\b(hold|Hold|press|Press|click|Click) (the )?(<b>)?([A-Z]\b|menu)");
            var found = new List<string>();
            foreach (string folder in new[] { "App", "Voice", "Terminal", "Play", "Host" })
                foreach (string file in Directory.GetFiles(Path.Combine(Application.dataPath, "ImagineVR/Scripts", folder), "*.cs", SearchOption.AllDirectories))
                {
                    if (Path.GetFileName(file) == "Controls.cs") continue;
                    foreach (string line in File.ReadAllLines(file))
                    {
                        if (line.TrimStart().StartsWith("//") || line.Contains("SessionLog.Write(")) continue;
                        foreach (Match said in Regex.Matches(line.Replace("\\n", " "), "\"((?:[^\"\\\\]|\\\\.)*)\""))
                            if (said.Groups[1].Value.Contains(" ") && name.IsMatch(said.Groups[1].Value)) found.Add(Path.GetFileName(file) + ": " + said.Value);
                    }
                }
            CollectionAssert.IsEmpty(found);
        }

        /// <summary>Every name is a name that a controller or a keyboard has, and nothing is bound that has none.</summary>
        [Test]
        public void EveryControlHasTheNameOfWhereItIs()
        {
            foreach (FieldInfo field in typeof(Controls).GetFields(BindingFlags.Static | BindingFlags.Public))
            {
                if (!(field.GetValue(null) is Control control)) continue;
                foreach (bool xr in new[] { false, true })
                {
                    string path = xr ? control.Headset : control.Desktop;
                    if (path == null || path.EndsWith("/thumbstick")) continue;
                    _xr = xr;
                    Assert.IsTrue(InputControlPath.Matches(path, Named(control.Name(xr), !path.Contains("{LeftHand}"))), field.Name + " is called " + control.Name(xr));
                }
            }
        }
    }
}
