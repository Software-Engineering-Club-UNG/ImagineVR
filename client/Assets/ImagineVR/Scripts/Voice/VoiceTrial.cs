using System;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Trying the microphone while playing alone (#186), where there is no panel to choose it from: help with nothing in the hands (HeldHelp says what they hold). The
    /// terminal shows how loud they are and says how it was, and the same button plays it back. To talk ends it, and what is said into it is no wish.
    /// </summary>
    public sealed class VoiceTrial : MonoBehaviour
    {
        const float Keeps = 20f;        // seconds, for whoever wants to hear it
        const float Rests = 0.3f;       // a stick that is pushed less only has a thumb on it

        Rig _rig;
        Terminal _terminal;
        Voice _voice;
        World _world;
        SoundCheck _check;
        TerminalState _before;
        bool _hushed, _folded;
        float _until, _offered = -1f;

        /// <summary>The first build, which whoever asks for help with nothing in their hands may have come for as well (#165).</summary>
        public Action ShowsFirst;

        public void Init(Rig rig, Terminal terminal, Voice voice, World world)
        {
            _rig = rig;
            _terminal = terminal;
            _voice = voice;
            _world = world;
            _check = new SoundCheck(gameObject);
        }

        /// <summary>It listens, or plays what it heard: nobody else does then.</summary>
        bool Goes => _check.Now is SoundCheck.Step.Listens or SoundCheck.Step.Plays;

        /// <summary>
        /// They ask for it. In a headset the stick that is clicked is the one that they walk and drive with, and a thumb that pushes it clicks it by accident:
        /// there it only counts while they stand still, on their own feet.
        /// </summary>
        bool Asks => _rig.HelpPressed && _rig.LeftGrabber.Held == null && _rig.RightGrabber.Held == null
            && (!_rig.XrActive || _rig.MoveStick.magnitude < Rests && !_world.Vehicle.Riding && !_world.Vehicle.Climber.Active);

        void Update()
        {
            bool asks = Asks;
            if (Time.unscaledTime < _offered && _rig.AltPressed && _rig.LeftGrabber.Held == null && _rig.RightGrabber.Held == null)
            {
                _offered = -1f;
                End();
                ShowsFirst();
            }
            if (_check.Now == SoundCheck.Step.Closed)
            {
                if (asks && !_voice.Recording) Begin();
            }
            else if (_rig.TalkPressed || !_rig.Tracked || asks && Goes)
            {
                if (_rig.TalkPressed && Goes) _terminal.Say("That ended the test, and nothing was sent. Hold " + Controls.Talk.Name(_rig.XrActive) + " again to speak.");
                End(!Goes);
            }
            else if (asks) _check.Play();
            else Ticks();

            // push-to-talk waits. It begins with a press, and the one that ended the test is over when it looks again
            if (Goes)
            {
                _hushed |= _voice.enabled;
                _voice.enabled = false;
            }
            else if (_hushed)
            {
                _hushed = false;
                _voice.enabled = true;
            }
        }

        void Begin()
        {
            _check.Open(true);
            _folded = _terminal.Collapsed;
            _terminal.SetCollapsed(false);
            Tells();
            if (_check.Now != SoundCheck.Step.Listens) { _check.Close(); return; }
            _before = _terminal.State;
            _terminal.SetState(TerminalState.Listening);
        }

        void Ticks()
        {
            SoundCheck.Step was = _check.Now;
            _check.Tick(Time.unscaledDeltaTime);
            if (was != SoundCheck.Step.Listens)
            {
                if (was == SoundCheck.Step.Plays) _until = Time.unscaledTime + Keeps;
                else if (Time.unscaledTime > _until) End(true);
                return;
            }
            _terminal.SetMic(_check.Level);
            if (_check.Finds == SoundCheck.Found.Nothing) return;
            Tells();
            _until = Time.unscaledTime + Keeps;
            Quiets();
            if (_check.Now == SoundCheck.Step.Has) _rig.Haptic(true, 0.3f, 0.05f);
            else End();
        }

        /// <summary>In the lines that can be read at a glance; a note is too faint.</summary>
        void Tells()
        {
            (string big, string small) = _check.Words(_rig.XrActive);
            Action<string> says = _check.Finds is SoundCheck.Found.NoMicrophone or SoundCheck.Found.NotAllowed or SoundCheck.Found.Silence ? _terminal.Error : _terminal.Say;
            says(big + ". " + small + (_check.Finds == SoundCheck.Found.Nothing ? "" : " " + Controls.AskHelp(_rig.XrActive) + (_check.Now == SoundCheck.Step.Has ? " to hear it." : " to try again.")));
            if (_check.Finds == SoundCheck.Found.Nothing || ShowsFirst == null) return;
            _terminal.Note(Controls.Alt.Name(_rig.XrActive) + " shows you a first build, step by step.");
            _offered = Time.unscaledTime + Keeps;
        }

        void Quiets()
        {
            _terminal.SetMic(0f);
            _terminal.SetState(_before == TerminalState.Problem || !_voice.Busy() ? TerminalState.Ready : _before);
        }

        /// <summary>Whatever it was doing, nothing of it is left. `read`: nor is there anything in the terminal that they have not read, so that it folds again if it was.</summary>
        public void End(bool read = false)
        {
            if (_check.Now == SoundCheck.Step.Closed) return;
            if (_terminal.State == TerminalState.Listening && _check.Now == SoundCheck.Step.Listens) Quiets();
            _check.Close();
            if (read && _folded) _terminal.SetCollapsed(true);
        }

        void OnApplicationFocus(bool focused) { if (!focused) End(); }
        void OnApplicationPause(bool paused) { if (paused) End(); }
        void OnDestroy() { _check?.Close(); }
    }
}
