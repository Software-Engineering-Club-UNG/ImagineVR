using System;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Try the microphone (#186), from the first panel, beside a Mac and out of a world. It listens as soon as the page opens, and one button does the rest: A plays back
    /// what was heard. In a world the Mac can also be asked what it makes of it. That builds nothing and costs nothing, and from here it can't be built.
    /// </summary>
    public sealed partial class QuestLobby
    {
        const float MeterWidth = 804f;

        SoundCheck _check;
        Box _meter, _level;
        Page _microphoneFrom;
        bool _askedToListen, _macHeard;
        string _tried;                                  // what the Mac is being asked, by the link's name for it
        (string Big, string Small)? _macSays;

        void BuildMicrophone()
        {
            _check = new SoundCheck(gameObject);
            _meter = HostLook.Block(_panel, "Meter", 48f, 216f, MeterWidth, 24f, HostLook.Raised, 12f);
            _level = HostLook.Block(_panel, "Level", 48f, 216f, MeterWidth, 24f, HostLook.Green, 12f);
            _link.Tried += MacSays;
        }

        /// <summary>With a Mac that can show what it heard first (#185) there are two things to choose from about it, and else only the one.</summary>
        void OptionOfVoice()
        {
            if (_menu) Option("Help & voice", () => Go(Page.Voice));
            else if (_link.CanCheck) Option("Voice", () => Go(Page.Voice));
            else Option("Try the microphone", () => OpenMicrophone(Page.Connecting));
        }

        void OfVoice(out string title, out string text)
        {
            title = _menu ? "Help & voice" : "Voice";
            text = !_link.CanCheck ? "" : _link.ChecksWords
                ? "You see what the Mac heard, and it is built when you say so."
                : "What you say is built at once. With \"Check my words first\" you see what was heard before it is.";
            if (_menu) Option("First build, step by step", () =>
            {
                _menu = false;
                Go(Page.Connecting);
                _play.ShowFirstRequestGuide();
            });
            Option("Try the microphone", () => OpenMicrophone(Page.Voice));
            if (_link.CanCheck) Option("Check my words first: " + (_link.ChecksWords ? "On" : "Off"), () => _link.ChecksWords = !_link.ChecksWords);
            Option("Back", () => Go(Page.Connecting));
        }

        void OpenMicrophone(Page from)
        {
            _microphoneFrom = from;
            _askedToListen = false;
            Go(Page.Microphone);
        }

        /// <summary>Once a frame while the page is open. `here`: somebody wears the headset, and the app is before them. Without them nobody listens and nothing is kept.</summary>
        void TickMicrophone(bool here)
        {
            if (_page != Page.Microphone) return;
            if (!here) { DropSample(); return; }
            if (_check.Now == SoundCheck.Step.Closed)
            {
                _check.Open(!_askedToListen);
                _askedToListen = true;
            }
            bool listened = _check.Now == SoundCheck.Step.Listens;
            _check.Tick(Time.unscaledDeltaTime);
            if (!listened || _check.Now != SoundCheck.Step.Has) return;
            _selected = 0;
            _rig.Haptic(true, 0.3f, 0.05f);
        }

        /// <summary>What was heard is gone, here and from what the Mac may still have before it. The microphone is free.</summary>
        void DropSample()
        {
            _check.Close();
            if (_tried != null) _link?.Drop(_tried);
            _tried = null;
            _macSays = null;
            _macHeard = false;
            _selected = 0;
        }

        void Microphone(out string title, out string text)
        {
            bool has = _check.Now is SoundCheck.Step.Has or SoundCheck.Step.Plays, asks = has && _tried == null && !_macHeard && _link.CanTry;
            (title, text) = _macSays ?? _check.Words(true);
            if (_check.Finds == SoundCheck.Found.Silence) text += " Then speak again.";
            if (asks && _macSays == null && _check.Now == SoundCheck.Step.Has && _check.Finds == SoundCheck.Found.Good) text += " The Mac can say what it heard: that is free, and builds nothing.";
            if (_check.Now == SoundCheck.Step.Listens) Option("Listening…", () => { });      // (whoever holds A to speak, as in a world, does no harm)
            if (has)
            {
                if (_check.Now == SoundCheck.Step.Plays) Option("Stop", _check.Stop);
                else Option("Play it back", _check.Play);
                Option("Try again", DropSample);
            }
            if (asks) Option("What did the Mac hear?", AskMac);
            Option("Back", () => Go(_microphoneFrom));
        }

        void AskMac()
        {
            _selected = 0;
            _tried = _link.Try(_check.Wav());
            _macSays = _tried == null ? ("Not just now", "The Mac can't be asked just now. Try it again in a moment.")
                : ("The Mac is listening to it", _play.Voice.Busy() ? "It is still building, and this comes after that." : "It costs nothing, and nothing is built.");
        }

        void MacSays(WishNotice notice)
        {
            if (notice.Request != _tried)
            {
                if (notice.State == "heard") _link.Drop(notice.Request);        // they were gone before the Mac had it
                return;
            }
            if (notice.Line.Text("op") == "transcript" && notice.Line.Text("text") is string heard && heard.Trim().Length > 0)
            {
                heard = heard.Trim();
                if (heard.Length > 70) heard = heard.Substring(0, 69).TrimEnd() + "…";
                _macHeard = true;
                _macSays = ("The Mac heard", "“" + heard + "” It was free, and nothing is built.");
            }
            if (!notice.Final) return;
            _tried = null;
            if (_macHeard) return;
            _macSays = notice.Code is "not_heard" or "not_made_out" ? ("The Mac heard no words", "Try again, and say a little more.")
                : ("The Mac can't say", notice.Code == "stopped" || notice.State != "failed" ? "Try it again in a moment." : HostedWishView.Guidance(notice.Code));
        }

        void DrawMicrophone()
        {
            bool shown = _page == Page.Microphone && _check.Now is SoundCheck.Step.Listens or SoundCheck.Step.Plays;
            _meter.gameObject.SetActive(shown);
            _level.gameObject.SetActive(shown && _check.Level > 0.01f);
            if (shown) HostLook.Move(_level.rectTransform, 48f, 216f, Mathf.Lerp(24f, MeterWidth, _check.Level), 24f);
        }
    }
}
