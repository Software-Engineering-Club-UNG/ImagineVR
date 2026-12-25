using System.Globalization;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Says what the things in the hands do, when asked: H at a desktop, a click of the left thumbstick in a headset, which
    /// does nothing else but try the microphone when they hold nothing (VoiceTrial). The label is made from the item's own action and its state at that moment (see <see cref="Words"/>),
    /// and changes as they change. Asking again puts it away, and it goes when the item leaves that hand. Nothing is asked of the server, and nothing is kept.
    /// </summary>
    public sealed class HeldHelp : MonoBehaviour
    {
        const int Left = 0, Right = 1;
        const string LetGo = "Release to drop or throw it.", Swung = "Swing it to knock someone down or strike things.";
        Rig _rig;
        readonly Callout[] _label = new Callout[2];
        readonly Prop[] _about = new Prop[2];
        readonly string[] _words = new string[2];

        public void Init(Rig rig)
        {
            _rig = rig;
            rig.Released += Let;
        }

        /// <summary>What is up by that hand, as the label on it says (rich text), or null when no label is.</summary>
        public string Shown(bool right)
        {
            Callout label = _label[right ? Right : Left];
            return label != null ? label.Said : null;
        }

        void OnDisable() { Put(Left); Put(Right); }

        void Update()
        {
            if (_rig == null) return;
            if (_rig.HelpPressed)
            {
                Prop right = _rig.RightGrabber.Held, left = _rig.LeftGrabber.Held;
                bool more = right != null && right != _about[Right] || left != null && left != _about[Left];
                foreach (bool r in new[] { true, false }) if (more) Show(r ? right : left, r); else Put(r ? Right : Left);
            }
            Refresh(Left, _rig.LeftGrabber);
            Refresh(Right, _rig.RightGrabber);
        }

        /// <summary>The label for what a hand holds goes up beside that hand, if it is not there already.</summary>
        void Show(Prop prop, bool right)
        {
            int h = right ? Right : Left;
            if (prop == null || _about[h] == prop) return;
            Put(h);
            string words = Words(prop, _rig.XrActive, right);
            _label[h] = Callout.Show(right ? _rig.RightHand : _rig.LeftHand, Vector3.zero, 0.13f, words, Hints.HandText, 0f);
            _about[h] = prop;
            _words[h] = words;
            SessionLog.Write("help", "hand", right ? "right" : "left", "asset", prop.Def.Id, "shown", _label[h] != null);
        }

        /// <summary>Puts the label away when its item has left that hand, and rewords it when what the item does now has changed.</summary>
        void Refresh(int h, Grabber hand)
        {
            if (_about[h] == null || _label[h] == null || _about[h].Holder != hand) { Put(h); return; }
            string now = Words(_about[h], _rig.XrActive, h == Right);
            if (now == _words[h]) return;
            _words[h] = now;
            _label[h].Reword(now);
        }

        /// <summary>Released from that hand, by a drop, a throw or a hand that takes it: whatever was up for the item goes.</summary>
        void Let(Prop prop, bool right)
        {
            int h = right ? Right : Left;
            if (_about[h] == prop) Put(h);
        }

        void Put(int h)
        {
            if (_label[h] != null) _label[h].Dismiss();
            _label[h] = null;
            _about[h] = null;
            _words[h] = null;
        }

        /// <summary>
        /// What the thing in a hand does, and what to do with it, in two lines at most. The numbers are the ones the code uses
        /// (the reaches and the fuse of HeldItemRuntime, a gun's FireEvery), and the words follow the item's state now. Anything
        /// it does not know of gets a line that is true of every held thing.
        /// </summary>
        public static string Words(Prop prop, bool xr, bool right)
        {
            string pull = Controls.Pull(xr, right);
            string hold = Controls.Keep(xr, right);
            HeldItemRuntime item = prop.GetComponent<HeldItemRuntime>();
            if (item != null && item.Profile != null) return OfAction(prop, item, pull, hold);
            // a weapon made with `fires` (or any blaster) fires with its trigger, held or tapped as its FireEvery works
            if (prop.Def.Behavior == "blaster") return OfGun(prop.Def, pull, hold);
            if (item == null && prop.Def.Tool && prop.Def.Behavior != "paint" && (World.Instance == null || !World.Instance.Rules.Handles("use", Rules.Of(prop)))) return Two(Swung, LetGo);
            if (prop.Def.Behavior == "paint") return Two(hold + " to paint with it.", LetGo);
            if (World.Instance != null && World.Instance.Rules.Handles("use", Rules.Of(prop))) return Two(pull + " to use it.", LetGo);
            return "Release to put it down, or throw it.";
        }

        static string OfAction(Prop prop, HeldItemRuntime item, string pull, string hold)
        {
            switch (item.Profile.Action)
            {
                case "firearm": return OfGun(prop.Def, pull, hold);
                case "melee": return Two(Swung, LetGo);
                case "powered_tool": return Two(hold + " to run it: sparks, and strikes within " + Metres(HeldItemRuntime.WeldReach) + ".", LetGo);
                case "weld": return Two(hold + " to weld continuously.", "It strikes what is within " + Metres(HeldItemRuntime.WeldReach) + " while held.");
                case "explosive":
                    if (item.Armed) return "Its fuse is lit: it goes off on its own.";
                    return Two("Release to start its " + Num(item.Profile.Fuse) + "-second fuse, then it goes off.", "Thrown or dropped, the fuse starts either way.");
                case "returning": return Two("Throw it: it flies out and comes back to the hand that threw it.", "Only a throw sends it off; a gentle drop does not.");
                case "disc": return Two("Throw it flat: it spins and glides.", "Only a throw sends it off; a gentle drop does not.");
                case "fishing": return Two(item.Cast ? pull + " to reel the line in." : pull + " to cast a line up to " + Metres(HeldItemRuntime.CastReach) + ".", LetGo);
                case "light": return Two(pull + " to turn it " + (item.LightOn ? "off." : "on."), LetGo);
                case "beam": return Two(hold + " to show a beam up to " + Metres(HeldItemRuntime.BeamReach) + ".", LetGo);
                case "scan": return Two(pull + " to scan what it points at, within " + Metres(HeldItemRuntime.ScanReach) + ".", LetGo);
                case "signal": return Two(pull + " to send a radio chirp.", LetGo);
                case "repair": return Two(pull + " at a loose object within " + Metres(HeldItemRuntime.TouchReach) + " to steady it.", LetGo);
                case "extinguish": return Two(hold + " to put out fire within " + Metres(HeldItemRuntime.TouchReach) + ".", LetGo);
                case "spray": return Two(hold + " to paint loose things within " + Metres(HeldItemRuntime.TouchReach) + ".", LetGo);
                case "camera": return Two(pull + " to take a photo of what it points at.", LetGo);
                case "grapple": return Two(pull + " at clear ground within " + Metres(HeldItemRuntime.GrappleReach) + " to be pulled there.", LetGo);
                case "teleport": return Two(pull + " at clear ground within " + Metres(HeldItemRuntime.TeleportReach) + " to jump there.", LetGo);
                case "music": return Two(pull + " to play a chime.", LetGo);
                case "drink":
                    if (item.Servings <= 0) return Two("It is empty.", LetGo);
                    return Two(pull + " to take a sip: " + item.Servings + (item.Servings == 1 ? " serving" : " servings") + " left.", LetGo);
                case "bubbles": return Two(hold + " to blow bubbles.", LetGo);
                case "confetti": return Two(pull + " to launch a burst of confetti.", LetGo);
                case "wand": return Two(hold + " to lift what you point at, within " + Metres(Grabber.WandReach) + ".", LetGo);
                default: return "Release to put it down, or throw it.";
            }
        }

        static string OfGun(AssetDef def, string pull, string hold)
        {
            string every = Num(def.FireEvery) + " seconds";
            if (def.Automatic) return Two(hold + " to keep firing, one shot every " + every + ".", LetGo);
            return Two(pull + " to fire one shot.", "Each new pull fires, no faster than every " + every + ".");
        }

        static string Two(string first, string second) => first + "\n" + second;
        static string Num(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);
        static string Metres(float value) => Num(value) + " metres";
    }
}
