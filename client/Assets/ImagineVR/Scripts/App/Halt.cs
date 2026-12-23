using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The two things the user can do about a turn without asking anyone: stop it, and take it back. Both
    /// are the headset's own doing and work with no server there.
    ///
    ///            headset (left controller)      desktop
    ///   stop     press menu                     Esc
    ///   undo     hold menu                      hold Esc, or U at once
    ///
    /// Stopping is done as the button goes down. Held on to, it counts down and then undoes, so what was
    /// just stopped can be taken back in one go, and nobody undoes anything by leaning on a button.
    /// </summary>
    public sealed class Halt : MonoBehaviour
    {
        /// <summary>How long the button is held before the last change is undone, and how long before the countdown shows.</summary>
        public const float UndoHold = 1.5f, UndoGrace = 0.45f;
        const float ShowSeconds = 2.5f;

        Rig _rig;
        Terminal _terminal;
        Conductor _conductor;
        Saves _saves;
        float _heldSince = -1f, _shownUntil = -1f;
        bool _stopped, _undoing, _typing;

        public void Init(Rig rig, Terminal terminal, Conductor conductor, Saves saves)
        {
            _rig = rig;
            _terminal = terminal;
            _conductor = conductor;
            _saves = saves;
            saves.Rig = rig;
            saves.Undone += () => Show("Undone");
        }

        void OnDisable() { _heldSince = -1f; }

        // the Esc that leaves the text box has done so before this frame's Update: it is not to stop anything as well
        void LateUpdate() { _typing = ImagineApp.Typing; }

        void Update()
        {
            _terminal.StopKey = _conductor.Busy ? _rig.XrActive ? "menu" : "Esc" : null;
            Tidy();
            if (_rig.UndoPressed) { Undo(); return; }
            if (_rig.HaltPressed && !_typing)
            {
                _heldSince = Time.unscaledTime;
                _stopped = Stop();
            }
            if (_undoing) _heldSince = -1f;     // one is enough
            if (_heldSince < 0f) return;
            float held = Time.unscaledTime - _heldSince;
            if (!_rig.HaltHeld)
            {
                _heldSince = -1f;
                if (held >= UndoGrace) _terminal.SetOverride(null);
                else if (!_stopped && !_saves.Loading) Show("Nothing to stop. Hold to undo");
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
                    (_saves.CanUndo ? Terminal.Tag(Terminal.Accent, new string(_terminal.Dot[0], lit)) + Terminal.Tag(Terminal.Faint, new string(_terminal.Dot[0], dots - lit)) : ""));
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

        /// <summary>Takes back the last turn that changed the place, after ending the one in hand. False when there is none, which is said.</summary>
        public bool Undo()
        {
            if (_saves.Loading)
            {
                if (!_undoing) _terminal.Note("a saved place is still being put up: undo when it is there");
                return false;
            }
            _conductor.Stop();      // or what is on its way would be built on the place that is put back
            if (!_saves.Undo())
            {
                SessionLog.Write("undo", "result", "nothing");
                _terminal.Note(_saves.NoUndo);
                Show("Nothing to undo");
                _rig.Haptic(false, 0.3f, 0.05f);
                return false;
            }
            SessionLog.Write("undo", "result", "begun");
            _undoing = true;
            _shownUntil = float.PositiveInfinity;
            _terminal.SetOverride(Terminal.Tag(Terminal.Accent, "Undoing" + _terminal.Ellipsis));
            Sfx.Play("whoosh", _terminal.transform.position, 0.6f, 0.8f);
            _rig.Haptic(false, 0.7f, 0.15f);
            return true;
        }

        /// <summary>In the status line, which is there however the terminal is folded.</summary>
        void Show(string text)
        {
            _undoing = false;
            _shownUntil = Time.unscaledTime + ShowSeconds;
            _terminal.SetOverride(Terminal.Tag(Terminal.Green, _terminal.Dot) + " " + Terminal.Tag(Terminal.Text, text));
        }

        /// <summary>Gives the status line back: in time, and at once when there is something newer to say in it.</summary>
        void Tidy()
        {
            if (_undoing && !_saves.Loading) { _undoing = false; _shownUntil = 0f; }       // it came to nothing: started over, say
            if (_shownUntil < 0f || Time.unscaledTime < _shownUntil && _terminal.State != TerminalState.Listening && (_undoing || !_conductor.Busy)) return;
            _shownUntil = -1f;
            _terminal.SetOverride(null);
        }
    }
}
