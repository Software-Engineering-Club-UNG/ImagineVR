using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// A newcomer's first build in three steps (#165): say something small, pick it up, change it. Each is told in the terminal, and beside the hand or the thing that
    /// it is about, and is over when it has really happened. What goes wrong leaves it where it is, with one hint. B ends all of it at any moment.
    /// It only watches: it asks nobody for anything, changes nothing in the world, and keeps nothing but that they know it now.
    /// </summary>
    public sealed class FirstBuild
    {
        public enum Step { Off, Say, Take, Change }

        /// <summary>What they could say. Nothing hangs on it: whatever they ask for is as good.</summary>
        public const string Something = "a red ball", Other = "make it blue";
        /// <summary>Seconds in a hand. Less is a hand that has let go too soon.</summary>
        const float Kept = 0.7f;
        /// <summary>So long what a wish has made may still be on its way here after its end.</summary>
        const float Comes = 2f;
        /// <summary>When nobody has taken it for so long, they are told once more how to.</summary>
        const float Slow = 25f;

        readonly Terminal _terminal;
        readonly Rig _rig;
        readonly Func<World> _world;
        readonly bool _labels;
        readonly HashSet<Prop> _before = new HashSet<Prop>();
        Callout _label;
        Prop _it, _in;
        string _id;
        bool _built, _changed, _hinted, _quiet;
        float _judged, _held, _waited;

        public Step Now { get; private set; }
        public bool On => Now != Step.Off;
        /// <summary>What to say next, for whoever suggests something, or null.</summary>
        public string Idea => Now == Step.Say ? Something : Now == Step.Change ? Other : null;
        /// <summary>It is at another step, or over.</summary>
        public event Action Went;
        /// <summary>Where they find it again.</summary>
        public Func<string> Again = () => "";
        int _begun = -1;

        /// <param name="labels">Nobody else says beside the hands how to talk, and beside what is given how to take it (Hints does).</param>
        public FirstBuild(Terminal terminal, Rig rig, Func<World> world, bool labels)
        {
            _terminal = terminal;
            _rig = rig;
            _world = world;
            _labels = labels;
        }

        static string Note => Path.Combine(ImagineApp.Data, "first-build.json");

        /// <summary>They have been through it on this headset or computer, or did not want it.</summary>
        public static bool Known => File.Exists(Note);

        static void Remember()
        {
            try { Saves.WriteBytesAtomic(ImagineApp.Data, Note, System.Text.Encoding.UTF8.GetBytes("{\"known\":true}"), keepBefore: false); }
            catch (Exception) { /* then it is offered once more */ }
        }

        string Asks(string what) => _rig.XrActive
            ? "Hold " + Controls.Talk.Name(true) + ", say \"" + what + "\", and let go."
            : "Press " + Controls.Type.Name(false) + " and type \"" + what + "\", or hold " + Controls.Talk.Name(false) + " and say it.";

        /// <summary>From the first step on, wherever it was. `cost`: what they should know of that before they ask for something.</summary>
        public void Begin(string cost = null)
        {
            SessionLog.Write("first_build", "what", "begun");
            _before.Clear();
            _built = _changed = false;
            _begun = Time.frameCount;
            World world = _world();
            if (world != null) _before.UnionWith(world.Props.All);
            _terminal.SetCollapsed(false);
            Goes(Step.Say, cost);
        }

        /// <summary>They are somewhere else, and nothing more is said of it.</summary>
        public void End()
        {
            if (!On) return;
            Unlabel();
            _before.Clear();
            _it = _in = null;
            Now = Step.Off;
            Went?.Invoke();
        }

        void Over(string how)
        {
            SessionLog.Write("first_build", "what", how, "at", Now.ToString());
            Remember();
            End();
        }

        void Goes(Step step, string more = null)
        {
            Unlabel();
            Now = step;
            _judged = -1f;
            _held = _waited = 0f;
            _hinted = false;
            _in = null;
            bool xr = _rig.XrActive;
            string skip = " " + Controls.Alt.Name(xr) + " skips this.";
            switch (step)
            {
                case Step.Say:
                    _terminal.Step("1 of 3", "Say something small", Asks(Something) + (more != null ? " " + more : "") + skip);
                    LabelTalk();
                    break;
                case Step.Take:
                    _terminal.Step("2 of 3", "Pick it up", (xr
                        ? "Reach for it, or point at it, and hold the " + Controls.GripR.Name(true) + ". Touching is not enough. It drops when you let go. "
                        : "Look at it and hold " + Controls.GripR.Name(false) + " for your right hand, or " + Controls.GripL.Name(false) + " for your left. It drops when you let go. ")
                        + (xr ? "What can be used, the " + Controls.Uses(true, true) + " uses." : "What can be used: " + Controls.GripR.Name(false) + " and " + Controls.Uses(false, true) + ", or " + Controls.GripL.Name(false) + " and " + Controls.Uses(false, false) + ".") + skip);
                    LabelIt();
                    break;
                case Step.Change:
                    _terminal.Step("3 of 3", "Change it", Asks(Other) + skip);
                    LabelTalk();
                    break;
            }
            Went?.Invoke();
        }

        void Hint(string text)
        {
            _hinted = true;
            _terminal.Event(text);
        }

        // ------------------------------------------------------------------ what happens

        /// <summary>A wish of theirs has put that into the world.</summary>
        public void Built(string op, string id)
        {
            if (!On) return;
            _built = true;
            // (what has the name of something that stands takes its place)
            if (Now != Step.Say && (op is "modify" or "remove" or "arrange" || id != null && id == _id)) _changed = true;
        }

        /// <summary>A wish of theirs is over. `wrong`: null if it went well, "" if they stopped it themselves, else what may help.</summary>
        public void Ended(string wrong = null)
        {
            if (!On) return;
            if (!string.IsNullOrEmpty(wrong)) { Hint(wrong); return; }
            if (Now == Step.Take) return;       // (what they have changed before they took it counts all the same)
            _judged = Time.unscaledTime;
            _quiet = wrong != null;
        }

        /// <summary>What helps with most of what goes wrong.</summary>
        public string Once => Now == Step.Take ? "" : "Nothing is lost. " + Asks(Idea);

        /// <summary>Once a frame. `skips`: B was pressed, and for nothing else. True: it was for this.</summary>
        public bool Tick(bool skips)
        {
            if (!On) return false;
            if (skips && _begun != Time.frameCount)       // (it may be what began it)
            {
                _terminal.Note("Skipped. " + Again());
                Over("skipped");
                return true;
            }
            if (_rig.TalkPressed && Now != Step.Take) Unlabel();
            World world = _world();
            if (world == null) return false;
            if (Now == Step.Take) Takes(world);
            else if (_judged >= 0f) Judges(world);
            return false;
        }

        void Judges(World world)
        {
            if (Now == Step.Say && (_it = Newest(world)) != null)
            {
                _id = _it.GroupId;
                _changed = false;
                Goes(Step.Take);
                return;
            }
            if (Now == Step.Change && _changed) { Finished(); return; }
            if (Time.unscaledTime - _judged < Comes) return;
            _judged = -1f;
            if (!_quiet)
                Hint(Now == Step.Change ? "Nothing was changed by that. Name the thing and say what should be different: \"make the ball bigger\"."
                    : _built ? "There is nothing in that to pick up. Ask for something small as well: \"" + Something + "\"."
                    : "Nothing was built by that. Say what you want to see: \"" + Something + "\".");
            _built = false;
        }

        /// <summary>What can be picked up and was not there when they began. Anything loose can.</summary>
        Prop Newest(World world)
        {
            List<Prop> all = world.Props.All;
            for (int i = all.Count - 1; i >= 0; i--) if (all[i] != null && !_before.Contains(all[i])) return all[i];
            return null;
        }

        void Takes(World world)
        {
            float dt = Time.unscaledDeltaTime;
            Prop held = _rig.RightGrabber.Held != null ? _rig.RightGrabber.Held : _rig.LeftGrabber.Held;
            if (held != null)
            {
                if (held != _in) { _in = held; _held = 0f; Unlabel(); }
                if ((_held += dt) < Kept) return;
                _rig.Haptic(_rig.RightGrabber.Held != null, 0.3f, 0.05f);
                if (_changed) Finished();
                else Goes(Step.Change);
                return;
            }
            if (_in != null)
            {
                _in = null;
                LabelIt();
                if (!_hinted) Hint("Keep holding: it drops when you let go.");
            }
            if (_it == null)
            {
                // undone, or taken away: another one will do
                if ((_it = Newest(world)) == null) { _built = false; Goes(Step.Say); return; }
                LabelIt();
            }
            if ((_waited += dt) > Slow && !_hinted) Hint(_rig.XrActive
                ? "Out of reach? Point your hand at it, up to nine metres away, and hold the " + Controls.GripR.Name(true) + "."
                : "Out of reach? Look straight at it, up to nine metres away, and hold " + Controls.GripR.Name(false) + ".");
        }

        void Finished()
        {
            _terminal.Say("That is how everything here is made: say it, take it, change it.");
            _terminal.Note(Again());
            Sfx.Play("done", _terminal.transform.position, 0.5f);
            Over("finished");
        }

        // ------------------------------------------------------------------ beside the hand, and beside the thing

        void Unlabel()
        {
            if (_label != null) _label.Dismiss();
            _label = null;
        }

        void LabelTalk()
        {
            if (!_labels && Now == Step.Say) return;
            bool xr = _rig.XrActive;
            _label = Callout.Show(_rig.RightHand, Rig.AButton, 0.09f, "hold <b>" + Controls.Talk.Name(xr) + "</b> and say <b>" + Idea + "</b>", Hints.HandText, 45f);
            if (_label != null && xr) _label.WithRing(0.011f);
        }

        void LabelIt()
        {
            Unlabel();
            if (_it == null || !_labels && _it.Given) return;
            string grip = _rig.XrActive ? "the <b>" + Controls.GripR.Name(true) + "</b>" : "<b>" + Controls.GripR.Name(false) + " / " + Controls.GripL.Name(false) + "</b>";
            _label = Callout.Show(_it.transform, Vector3.zero, 0.25f, "hold " + grip + " to take it", Hints.HandText, 0f);
            if (_label != null) _label.ByDistance = true;
        }
    }
}
