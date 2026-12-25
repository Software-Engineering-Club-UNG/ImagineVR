using System;
using UnityEngine.InputSystem;

namespace ImagineVR
{
    /// <summary>
    /// One thing the user can do with a button, a trigger, a stick or a key: where it is on a controller and at a desk, and
    /// so what it is called. The name is made from the binding, so that what is said of a control cannot be true of another.
    /// </summary>
    public sealed class Control
    {
        /// <summary>The path the input system knows it by, or null where there is none.</summary>
        public readonly string Headset, Desktop;
        readonly string _headset, _desktop;
        readonly Key _key;

        public Control(string headset, string desktop)
        {
            Headset = headset;
            Desktop = desktop;
            _headset = headset != null ? Called(headset) : null;
            _desktop = desktop != null ? Called(desktop) : null;
            if (desktop != null && desktop.StartsWith(Keys)) _key = (Key)Enum.Parse(typeof(Key), desktop.Substring(Keys.Length), true);
        }

        const string Keys = "<Keyboard>/", Left = "<XRController>{LeftHand}/", Right = "<XRController>{RightHand}/";

        /// <summary>What to call it to someone who wears a headset, or who sits at a desk.</summary>
        public string Name(bool xr) => (xr ? _headset : _desktop) ?? throw new InvalidOperationException("there is no such control " + (xr ? "in a headset" : "at a desk") + ": " + (Headset ?? Desktop));

        /// <summary>Its key went down in this frame. For what only a desk has; the rest is asked of the Rig.</summary>
        public bool Struck => _key != Key.None && Keyboard.current != null && Keyboard.current[_key].wasPressedThisFrame;
        public bool Down => _key != Key.None && Keyboard.current != null && Keyboard.current[_key].isPressed;

        static string Called(string path)
        {
            switch (path)
            {
                case Right + "primaryButton": return "A";
                case Right + "secondaryButton": return "B";
                case Left + "primaryButton": return "X";
                case Left + "secondaryButton": return "Y";
                case Left + "menu": return "menu";
                case Left + "grip": case Right + "grip": return "grip";
                case Left + "trigger": return "left trigger";
                case Right + "trigger": return "right trigger";
                case Left + "thumbstick": case Left + "thumbstickClicked": return "left stick";
                case Right + "thumbstick": case Right + "thumbstickClicked": return "right stick";
                case "<Mouse>/leftButton": return "left mouse";
                case "<Mouse>/rightButton": return "right mouse";
                case Keys + "escape": return "Esc";
                case Keys + "pageUp": return "PgUp";
                case Keys + "pageDown": return "PgDn";
            }
            if (!path.StartsWith(Keys)) throw new ArgumentException("nobody has said what this is called: " + path);
            string key = path.Substring(Keys.Length);
            return char.ToUpperInvariant(key[0]) + key.Substring(1);      // E, Space, Enter, F12
        }
    }

    /// <summary>
    /// Every control that has a name in something the user reads: the Rig binds from here, and the welcome, the hints, the
    /// label on what is held and the terminal's own lines name them from here.
    /// </summary>
    public static class Controls
    {
        const string L = "<XRController>{LeftHand}/", R = "<XRController>{RightHand}/", K = "<Keyboard>/";

        public static readonly Control
            Talk = new Control(R + "primaryButton", K + "space"),
            Alt = new Control(R + "secondaryButton", K + "b"),
            Menu = new Control(L + "primaryButton", K + "r"),
            Fold = new Control(L + "secondaryButton", K + "c"),
            Halt = new Control(L + "menu", K + "escape"),
            Help = new Control(L + "thumbstickClicked", K + "h"),
            GripR = new Control(R + "grip", K + "e"),
            GripL = new Control(L + "grip", K + "q"),
            TriggerR = new Control(R + "trigger", "<Mouse>/leftButton"),
            TriggerL = new Control(L + "trigger", K + "z"),
            StickR = new Control(R + "thumbstick", null),
            StickL = new Control(L + "thumbstick", null),
            StickClick = new Control(R + "thumbstickClicked", K + "t"),
            GetOff = new Control(R + "thumbstickClicked", K + "q"),      // (clicked in a headset, and held at a desk: see Vehicle)
            // what only a desk has
            Undo = new Control(null, K + "u"),
            Redo = new Control(null, K + "y"),
            Earlier = new Control(null, K + "pageUp"),
            Later = new Control(null, K + "pageDown"),
            Latest = new Control(null, K + "end"),
            LookHold = new Control(null, "<Mouse>/rightButton"),
            Type = new Control(null, K + "enter"),
            StartOver = new Control(null, K + "f12"),
            Recap = new Control(null, K + "i"),
            Send = new Control(null, K + "enter"),       // (these two on the Mac's page, for what a friend sends)
            LetBe = new Control(null, K + "escape");

        public static Control Grip(bool right) => right ? GripR : GripL;
        public static Control Trigger(bool right) => right ? TriggerR : TriggerL;

        /// <summary>Using what a hand holds, as an order: at once, and to go on with it. At a desk each hand has its own.</summary>
        public static string Pull(bool xr, bool right) => xr ? "Pull the trigger" : right ? "Click" : "Press " + TriggerL.Name(false);
        public static string Keep(bool xr, bool right) => xr ? "Hold the trigger" : right ? "Hold the mouse button" : "Hold " + TriggerL.Name(false);
        /// <summary>The same as a thing that is done, for a row of them.</summary>
        public static string Uses(bool xr, bool right) => xr ? "trigger" : right ? "click" : TriggerL.Name(false);

        /// <summary>Asking what the hands hold, or with nothing in them trying the microphone; as an order.</summary>
        public static string AskHelp(bool xr) => (xr ? "Click " : "Press ") + Help.Name(xr);

        /// <summary>Between two things in a row of the welcome.</summary>
        public const string Gap = "   ";

        /// <summary>One thing the welcome says: what to do, and what that does.</summary>
        public readonly struct Lesson
        {
            public readonly string Do, Does;
            public Lesson(string @do, string does) { Do = @do; Does = does; }
        }

        /// <summary>
        /// What a newcomer is told when the app starts, a row at a time. ControlsTests does every one of these, by the name it has
        /// here, and sees whether that comes of it: a row that is added wants a way to try it there.
        /// </summary>
        public static Lesson[][] Welcome(bool xr)
        {
            Lesson Of(string @do, string does) => new Lesson(@do, does);
            if (xr) return new[]
            {
                new[] { Of("hold " + Talk.Name(true), "and speak") },
                new[] { Of("hold " + GripR.Name(true), "to take"), Of("release", "to drop"), Of(Uses(true, true), "to use") },
                new[] { Of(Fold.Name(true), "tucks this away"), Of(Menu.Name(true), "recentres"), Of("hold " + Menu.Name(true), "starts over") },
                new[] { Of(Halt.Name(true), "stops building"), Of("hold " + Halt.Name(true), "undoes"), Of(Halt.Name(true) + " + " + Alt.Name(true), "redoes") },
                new[] { Of(StickR.Name(true) + " up", "reads back what has gone by") },
                new[] { Of("click " + Help.Name(true), "says what the thing in your hand does") },
                new[] { Of("click " + Help.Name(true), "tries your microphone, with empty hands") }
            };
            return new[]
            {
                new[] { Of(Type.Name(false), "to type"), Of("hold " + Talk.Name(false), "to speak"), Of("hold " + LookHold.Name(false), "to look") },
                new[] { Of("hold " + GripR.Name(false), "to take"), Of("release", "to drop"), Of(Uses(false, true), "to use") },
                new[] { Of(Fold.Name(false), "tucks this away"), Of(StartOver.Name(false), "starts over"), Of(Earlier.Name(false), "reads back") },
                new[] { Of(Halt.Name(false), "stops building"), Of(Undo.Name(false), "undoes"), Of(Redo.Name(false), "redoes") },
                new[] { Of(Help.Name(false), "says what the thing in your hand does") },
                new[] { Of(Help.Name(false), "tries your microphone, with empty hands") }
            };
        }
    }
}
