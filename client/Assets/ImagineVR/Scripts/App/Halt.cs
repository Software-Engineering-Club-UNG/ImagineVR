using UnityEngine;
using UnityEngine.InputSystem;

namespace ImagineVR
{
    /// <summary>
    /// What the user can do about a turn without asking anyone: stop it, undo what it did, redo that, and take back
    /// one that still waits. All of it is the headset's own doing and works with no server there.
    ///
    ///              headset                                  desktop
    ///   stop       press menu (left controller)             Esc
    ///   undo       hold menu                                hold Esc, or U at once
    ///   redo       hold menu and press B                    Y
    ///   take back  point an empty hand at the request in    its number, 1 to 9
    ///              the terminal, and pull the trigger
    ///   what came  the same, at what the terminal says      I
    ///   of it      of the last build
    ///
    /// Stopping is done as the button goes down. Held on to, it counts down and then undoes, so what was
    /// just stopped can be taken back in one go, and nobody undoes anything by leaning on a button.
    /// </summary>
    public sealed class Halt : MonoBehaviour
    {
        /// <summary>How long the button is held before the last change is undone, and how long before the countdown shows.</summary>
        public const float UndoHold = 1.5f, UndoGrace = 0.45f;
        const float ShowSeconds = 2.5f;
        /// <summary>How long a request must have been pointed at to be taken back: the list moves up as one is sent, and what has only just come under the hand was not meant.</summary>
        public const float Steady = 0.25f;

        Rig _rig;
        Terminal _terminal;
        Conductor _conductor;
        Saves _saves;
        float _heldSince = -1f, _shownUntil = -1f;
        bool _stopped, _undoing, _typing, _whileBusy;

        /// <summary>What a hand points at in the list of what waits.</summary>
        struct Aim { public int Number, Before, Frame; public float Since; }
        Aim _left, _right;

        public void Init(Rig rig, Terminal terminal, Conductor conductor, Saves saves)
        {
            _rig = rig;
            _terminal = terminal;
            _conductor = conductor;
            _saves = saves;
            saves.Rig = rig;
            saves.Stepped += undo => Show(undo ? "Undone. " + (rig.XrActive ? "Menu + B" : "Y") + " redoes it" : "Redone");
            rig.Pointing = Point;
            // menu held and a trigger pulled to ask what a held thing does (HeldHelp): that hold is not an undo, as B's is not a redo
            rig.Asked += (prop, right) => { _heldSince = -1f; _terminal.SetOverride(null); };
        }

        void OnDisable() { _heldSince = -1f; }

        // the Esc that leaves the text box has done so before this frame's Update: it is not to stop anything as well
        void LateUpdate()
        {
            _typing = ImagineApp.Typing;
            // a hand that has taken something, or is busy otherwise, points at nothing here
            if (_left.Number != 0 && _left.Frame != Time.frameCount) _left = default;
            if (_right.Number != 0 && _right.Frame != Time.frameCount) _right = default;
            _terminal.Pick(_right.Number != 0 ? _right.Number : _left.Number);
        }

        void Update()
        {
            _terminal.StopKey = _conductor.Busy ? _rig.XrActive ? "menu" : "Esc" : null;
            _terminal.SetRequestHint(_rig.XrActive ? "point at one and pull the trigger to take it back" : "press its number to take it back");
            _terminal.SetRecapKey(_rig.XrActive ? "trigger" : "I");
            if (!_rig.XrActive && !ImagineApp.Typing && !_typing && Keyboard.current != null)
            {
                for (int n = 1; n <= 9 && _conductor.Busy; n++) if (Keyboard.current[Key.Digit1 + (n - 1)].wasPressedThisFrame) Withdraw(n);
                if (Keyboard.current.iKey.wasPressedThisFrame) _terminal.TellRecap();
            }
            Tidy();
            if (_rig.UndoPressed) { Undo(); return; }
            if (_rig.RedoPressed) { Redo(); return; }
            if (_rig.HaltPressed && !_typing)
            {
                _heldSince = Time.unscaledTime;
                _stopped = Stop();
            }
            if (_undoing) _heldSince = -1f;     // one is enough
            if (_heldSince < 0f) return;
            if (_rig.RedoHeld)
            {
                _heldSince = -1f;
                _terminal.SetOverride(null);
                Redo();
                return;
            }
            float held = Time.unscaledTime - _heldSince;
            if (!_rig.HaltHeld)
            {
                _heldSince = -1f;
                if (held >= UndoGrace) _terminal.SetOverride(null);
                else if (!_stopped && !_saves.Loading) Show("Nothing to stop. Hold to undo" + (_saves.CanRedo && _rig.XrActive ? ", and B to redo" : ""));
            }
            else if (held >= UndoHold)
            {
                _heldSince = -1f;
                _terminal.SetOverride(null);
                Undo();
            }
            else if (held >= UndoGrace)
            {
                const int dots = 10;
                int lit = Mathf.Clamp(Mathf.CeilToInt((held - UndoGrace) / (UndoHold - UndoGrace) * dots), 0, dots);
                _shownUntil = -1f;
                _terminal.SetOverride(Terminal.Tag(Terminal.Yellow, _saves.CanUndo ? "Keep holding to undo " : "Nothing to undo ") +
                    (_saves.CanUndo ? Terminal.Tag(Terminal.Accent, new string(_terminal.Dot[0], lit)) + Terminal.Tag(Terminal.Faint, new string(_terminal.Dot[0], dots - lit)) : "") +
                    (_saves.CanRedo ? Terminal.Tag(Terminal.Dim, _rig.XrActive ? " B redoes" : " Y redoes") : ""));
                if (_saves.CanUndo && Time.frameCount % 6 == 0) _rig.Haptic(false, 0.15f + 0.5f * lit / dots, 0.03f);
            }
        }

        /// <summary>Ends what is being built, where it stands. False when nothing was.</summary>
        public bool Stop()
        {
            if (!_conductor.Stop()) return false;
            Show("Stopped");
            Sfx.Play("release", _terminal.transform.position, 0.6f);
            _rig.Haptic(false, 0.6f, 0.08f);
            return true;
        }

        /// <summary>Takes back the request that waits under this number, and no other. False when there is none, which is said if it is the one that has just started.</summary>
        public bool Withdraw(int number)
        {
            if (_conductor.Withdraw(number))
            {
                Show("Took back #" + number, true);
                Sfx.Play("release", _terminal.transform.position, 0.6f);
                return true;
            }
            if (_conductor.HasStarted(number))
            {
                SessionLog.Write("withdraw", "number", number, "result", "started");
                _terminal.Note("#" + number + " has already started, so it is not taken back: " + (_rig.XrActive ? "menu" : "Esc") + " stops it");
                Show("#" + number + " has already started", true);
            }
            return false;
        }

        /// <summary>An empty hand points somewhere, and has perhaps just pulled its trigger: true when that was for something that waits.</summary>
        bool Point(Grabber hand, bool pulled)
        {
            ref Aim aim = ref (hand.Right ? ref _right : ref _left);
            int number = _terminal.RequestAt(hand.transform.position, hand.transform.forward);
            aim.Frame = Time.frameCount;
            if (number != aim.Number)
            {
                aim.Before = aim.Number;
                aim.Number = number;
                aim.Since = Time.unscaledTime;
                if (number != 0) _rig.Haptic(hand.Right, 0.18f, 0.02f);
            }
            if (!pulled) return false;
            if (Time.unscaledTime - aim.Since >= Steady)
            {
                if (number == 0)
                {
                    if (!_terminal.RecapAt(hand.transform.position, hand.transform.forward)) return false;
                    _terminal.TellRecap();
                    _rig.Haptic(hand.Right, 0.3f, 0.04f);
                    return true;
                }
                if (Withdraw(number)) _rig.Haptic(hand.Right, 0.6f, 0.08f);
                return true;
            }
            // it was pointed at and went, as it was sent: that is what the user is told, and nothing else is taken for it
            if (_conductor.HasStarted(aim.Before)) Withdraw(aim.Before);
            return number != 0 || aim.Before != 0;
        }

        /// <summary>Takes back the last turn that changed the place, after ending the one in hand. False when there is none, which is said.</summary>
        public bool Undo() => Go(true);

        /// <summary>Brings back what was undone last. What is being built then stops as well, and if it had changed anything there is nothing to redo.</summary>
        public bool Redo() => Go(false);

        bool Go(bool undo)
        {
            string what = undo ? "undo" : "redo";
            if (_saves.Loading)
            {
                if (!_undoing) _terminal.Note("a saved place is still being put up: " + what + " when it is there");
                return false;
            }
            _conductor.Stop();      // or what is on its way would be built on the place that is put back
            if (!(undo ? _saves.Undo() : _saves.Redo()))
            {
                SessionLog.Write(what, "result", "nothing");
                _terminal.Note(undo ? _saves.NoUndo : _saves.NoRedo);
                Show("Nothing to " + what);
                _rig.Haptic(false, 0.3f, 0.05f);
                return false;
            }
            SessionLog.Write(what, "result", "begun");
            _undoing = true;
            _shownUntil = float.PositiveInfinity;
            _terminal.SetOverride(Terminal.Tag(Terminal.Accent, (undo ? "Undoing" : "Redoing") + _terminal.Ellipsis));
            Sfx.Play("whoosh", _terminal.transform.position, 0.6f, undo ? 0.8f : 1.1f);
            _rig.Haptic(false, 0.7f, 0.15f);
            return true;
        }

        /// <summary>In the status line, which is there however the terminal is folded. `whileBusy`: over what is going on, too.</summary>
        void Show(string text, bool whileBusy = false)
        {
            if (whileBusy && _undoing) return;
            _undoing = false;
            _whileBusy = whileBusy;
            _shownUntil = Time.unscaledTime + ShowSeconds;
            _terminal.SetOverride(Terminal.Tag(Terminal.Green, _terminal.Dot) + " " + Terminal.Tag(Terminal.Text, text));
        }

        /// <summary>Gives the status line back: in time, and at once when there is something newer to say in it.</summary>
        void Tidy()
        {
            if (_undoing && !_saves.Loading) { _undoing = false; _shownUntil = 0f; }       // it came to nothing: started over, say
            if (_shownUntil < 0f || Time.unscaledTime < _shownUntil && _terminal.State != TerminalState.Listening && (_undoing || _whileBusy || !_conductor.Busy)) return;
            _shownUntil = -1f;
            _terminal.SetOverride(null);
        }
    }
}
