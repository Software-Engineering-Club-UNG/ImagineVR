using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// A small label that floats beside something and says how to use it, with an optional
    /// pulsing ring marking the exact spot (a button). It follows its anchor, faces the user,
    /// and goes away when dismissed, when its time is up, or when its anchor does.
    /// </summary>
    public sealed class Callout : MonoBehaviour
    {
        Transform _anchor, _head;
        Vector3 _offset;
        float _lift, _until, _shown;
        bool _leaving;
        float _em;
        /// <summary>Sized by how far off it is, as other words in the world are: for bubbles over people.</summary>
        public bool ByDistance;
        GameObject _ring;
        Material _panel;
        TextMeshPro _words;
        Transform _backing;
        string _said;

        /// <param name="offset">Where on the anchor, in the anchor's own space.</param>
        /// <param name="lift">Metres straight up from there (negative hangs it below).</param>
        /// <param name="life">Seconds before it leaves on its own; 0 stays until dismissed.</param>
        public static Callout Show(Transform anchor, Vector3 offset, float lift, string rich, float fontSize, float life)
        {
            World world = World.Instance;
            if (anchor == null || world == null || world.Font == null) return null;
            var go = new GameObject("Callout");
            go.transform.SetParent(world.transform.parent, false);
            Callout c = go.AddComponent<Callout>();
            c._anchor = anchor;
            c._head = world.Head;
            c._em = fontSize * 0.1f;
            c._offset = offset;
            c._lift = lift;
            c._until = life > 0f ? Time.time + life : float.MaxValue;

            var textGo = new GameObject("Text");
            textGo.transform.SetParent(go.transform, false);
            textGo.transform.localPosition = new Vector3(0f, 0f, -0.002f);
            TextMeshPro tmp = textGo.AddComponent<TextMeshPro>();
            tmp.font = world.Font;
            tmp.fontSize = fontSize;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.richText = true;
            tmp.textWrappingMode = TextWrappingModes.NoWrap;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.color = Color.white;
            tmp.text = Terminal.Tag(Terminal.Text, rich);
            var tr = textGo.GetComponent<MeshRenderer>();
            tr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            tr.receiveShadows = false;

            var back = GameObject.CreatePrimitive(PrimitiveType.Quad);
            back.name = "Back";
            Destroy(back.GetComponent<Collider>());
            back.transform.SetParent(go.transform, false);
            c._panel = new Material(Shader.Find("ImagineVR/Panel")) { name = "Callout" };
            c._panel.SetFloat("_TitleHeight", 0f);
            c._panel.SetColor("_GlowColor", Pal.Hex(Terminal.Accent));
            c._words = tmp;
            c._backing = back.transform;
            c._said = rich;
            c.Fit();
            var br = back.GetComponent<MeshRenderer>();
            br.sharedMaterial = c._panel;
            br.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            go.transform.localScale = Vector3.zero;
            c.Place();
            return c;
        }

        /// <summary>Adds a pulsing ring lying on the anchor at the callout's spot, to mark a button.</summary>
        public Callout WithRing(float radius)
        {
            _ring = new GameObject("HintRing");
            _ring.transform.SetParent(_anchor, false);
            _ring.transform.localPosition = _offset;
            var mb = new MeshBuilder();
            mb.Col(Color.white).Torus(Vector3.zero, radius, radius * 0.22f, 20, 6);
            _ring.AddComponent<MeshFilter>().sharedMesh = mb.Build("HintRing");
            MeshRenderer mr = _ring.AddComponent<MeshRenderer>();
            var material = new Material(Shader.Find("ImagineVR/Unlit")) { name = "HintRing" };
            material.SetColor("_Color", Pal.Hex(Terminal.Accent));
            mr.sharedMaterial = material;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return this;
        }

        public void Dismiss() { _leaving = true; }

        /// <summary>What it says now, as it was given (rich text).</summary>
        public string Said => _said;

        /// <summary>Says something else in the same place: the words are measured again, and the panel behind them follows.</summary>
        public void Reword(string rich)
        {
            _said = rich;
            _words.text = Terminal.Tag(Terminal.Text, rich);
            Fit();
        }

        /// <summary>Sizes the words, and the panel behind them, to what they say now.</summary>
        void Fit()
        {
            _words.ForceMeshUpdate();
            Vector2 size = _words.GetPreferredValues();
            _words.rectTransform.sizeDelta = size;
            float pad = size.y * 0.55f;
            _backing.localScale = new Vector3(size.x + pad * 2f, size.y + pad, 1f);
            _panel.SetVector("_Size", new Vector4(size.x + pad * 2f, size.y + pad, 0f, 0f));
            _panel.SetFloat("_Radius", (size.y + pad) * 0.5f);
            _panel.SetFloat("_Border", Mathf.Max(0.0012f, size.y * 0.06f));
        }

        void Place()
        {
            Vector3 p = _anchor.TransformPoint(_offset) + Vector3.up * _lift;
            transform.position = p;
            if (_head == null) return;
            Vector3 away = p - _head.position;
            if (away.sqrMagnitude > 0.0001f) transform.rotation = Quaternion.LookRotation(away, Vector3.up);
        }

        void LateUpdate()
        {
            if (_anchor == null || !_anchor.gameObject.activeInHierarchy || Time.time > _until) _leaving = true;
            _shown = Mathf.MoveTowards(_shown, _leaving ? 0f : 1f, Time.deltaTime / 0.25f);
            if (_leaving && _shown <= 0f) { Destroy(gameObject); return; }
            if (_anchor != null) Place();
            float size = ByDistance && _head != null ? ReadableLabel.Scale(_em, Vector3.Distance(transform.position, _head.position)) : 1f;
            transform.localScale = Vector3.one * size * (_leaving ? Ease.Smooth(_shown) : Ease.OutBack(_shown));
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 5f);
            _panel.SetFloat("_Glow", 0.45f + 0.4f * pulse);
            if (_ring != null) _ring.transform.localScale = Vector3.one * (1f + 0.3f * pulse) * Mathf.Clamp01(_shown * 2f);
        }

        void OnDestroy()
        {
            if (_ring != null) Destroy(_ring);
            if (_panel != null) Destroy(_panel);
        }
    }

    /// <summary>
    /// Tells a newcomer the few things they cannot guess, each at the moment it matters and
    /// only until they have done it:
    ///   - how to talk, once, when they arrive (a ring on the A button);
    ///   - how to take something they asked for, beside the thing itself;
    ///   - what the thing in their hand does, the first couple of times;
    ///   - how to put the terminal away, once a world is built and it is in the way.
    /// Nothing here stays on screen. <see cref="Arm"/> starts over, for the next person.
    /// </summary>
    public sealed class Hints : MonoBehaviour
    {
        public Rig Rig;
        public Terminal Terminal;
        public Func<World> World;
        /// <summary>Something is being built that they asked for.</summary>
        public Func<bool> Busy = () => false;
        /// <summary>What they ride now, or null.</summary>
        public Func<Ridden?> Ride = () => null;
        /// <summary>Somebody else leads them just now, and nothing is said here.</summary>
        public Func<bool> Silent = () => false;

        public readonly struct Ridden
        {
            public readonly string Asset, Drive;
            public readonly bool Flies, OnRails;
            public readonly float Speed;
            public Ridden(string asset, string drive, bool flies, bool onRails, float speed) { Asset = asset; Drive = drive; Flies = flies; OnRails = onRails; Speed = speed; }
        }

        /// <summary>The size of the words on a hand's label (also the help label, HeldHelp).</summary>
        public const float HandText = 0.2f;
        const float TalkLife = 45f, TerminalText = 0.34f;
        const int TeachTakes = 3, TeachUses = 2, TeachFolds = 2, TeachRides = 3;

        Callout _talk, _fold, _use, _ride;
        readonly Dictionary<Prop, Callout> _take = new Dictionary<Prop, Callout>();
        bool _talkOwed, _rideOwed, _rideFlies;
        float _talkAt;
        int _takes, _uses, _folds, _rides;

        void Start()
        {
            Rig.Grabbed += OnGrabbed;
            Rig.Released += (prop, right) => { if (_use != null) { _use.Dismiss(); _use = null; } };
        }

        /// <summary>Starts the hints over, as for someone who has just put the headset on.</summary>
        public void Arm()
        {
            Away();
            _takes = _uses = _folds = _rides = 0;
            _talkOwed = true;
            _talkAt = Time.time + 2f;   // after the welcome has typed itself out
        }

        /// <summary>Takes down what is up, and forgets none of what they know.</summary>
        public void Away()
        {
            foreach (Callout c in new[] { _talk, _fold, _use, _ride }) if (c != null) c.Dismiss();
            foreach (Callout c in _take.Values) if (c != null) c.Dismiss();
            _take.Clear();
            _talk = _fold = _use = _ride = null;
        }

        bool Xr => Rig.XrActive;

        void Update()
        {
            // how to talk: shown once on arrival, gone the moment they do it (or after a while regardless)
            bool silent = Silent();
            if (silent) Away();
            if (_talkOwed && Time.time >= _talkAt && !ImagineApp.Quiet && !silent)
            {
                _talkOwed = false;
                string text = "hold " + B(Controls.Talk) + (Xr ? " and say what you imagine" : " and speak, or " + B(Controls.Type) + " to type");
                _talk = Callout.Show(Rig.RightHand, Rig.AButton, 0.09f, text, HandText, TalkLife);
                if (_talk != null && Xr) _talk.WithRing(0.011f);
                SessionLog.Write("hint", "what", "talk");
            }
            if (Rig.TalkPressed || Busy())   // they have asked for something, one way or another
            {
                _talkOwed = false;
                if (_talk != null) { _talk.Dismiss(); _talk = null; }
            }

            // how to make a ride go: it stays until they set it going, or get off
            if (_rideOwed && !silent) { _rideOwed = false; OfferRide(_rideFlies); }      // (they may have come in on it)
            Ridden? on = Ride();
            bool moving = on is Ridden going && Mathf.Abs(going.Speed) > 0.5f;
            if (_ride != null && (moving || on == null)) { _ride.Dismiss(); _ride = null; }
            if (moving) _rides = TeachRides;   // they have found it

            if (Terminal.Collapsed)
            {
                _folds = TeachFolds;   // they have found it
                if (_fold != null) { _fold.Dismiss(); _fold = null; }
            }
            else if (World() is World world && !world.IsDark && !Busy() && Mathf.Max(Mathf.Abs(Rig.Stick.x), Rig.MoveStick.magnitude) > 0.6f) OfferFold();   // walking with the terminal in the way
        }

        /// <summary>
        /// A ride that is not moving looks broken: in testing a dragon and a flying saucer were
        /// each sat on for a minute without the stick being touched. So the stick is pointed out.
        /// </summary>
        public void Mounted(bool flies)
        {
            _rideOwed = true;       // once it is known whether it runs on rails
            _rideFlies = flies;
        }

        void OfferRide(bool flies)
        {
            if (_rides >= TeachRides || ImagineApp.Quiet || Silent() || !(Ride() is Ridden on) || on.OnRails) return;
            _rides++;
            if (_ride != null) _ride.Dismiss();
            _ride = Callout.Show(Rig.LeftHand, Vector3.zero, 0.2f, Riding(on.Drive, flies || on.Flies, Xr), HandText, 0f);
            SessionLog.Write("hint", "what", "ride", "asset", on.Asset);
        }

        /// <summary>How what they ride goes, by the kind of drive it has (null: it goes where the stick points), and how to get off it. What Vehicle.ReadDrive makes of the controls.</summary>
        public static string Riding(string drive, bool flies, bool xr)
        {
            string left = "<b>" + Controls.StickL.Name(true) + "</b>", right = "<b>" + Controls.StickR.Name(true) + "</b>", how;
            switch (drive)
            {
                case null:
                    string go = flies ? "fly" : "drive";
                    how = xr ? left + " to " + go + " and strafe · " + right + " turns 45°" : "<b>W A S D</b> to " + go + " and strafe";
                    break;
                case "plane": case "glider":
                    how = xr ? left + " up for more throttle · " + right + " back to climb, aside to roll" : "<b>Up</b> for more throttle · <b>W</b> to climb, <b>A D</b> to roll";
                    break;
                case "heli": case "hover": case "space":
                    how = xr ? left + " to fly level · " + right + " up to climb, aside to turn" : "<b>W A S D</b> to fly level · <b>Up</b> to climb, <b>Left Right</b> to turn";
                    break;
                default:
                    how = xr ? "<b>" + Controls.TriggerR.Name(true) + "</b> to go, <b>" + Controls.TriggerL.Name(true) + "</b> to brake and back up · " + left + " steers"
                             : "<b>W</b> to go, <b>S</b> to brake and back up · <b>A D</b> steer";
                    break;
            }
            // (nobody steps out of what is up in the air, or at a desk off what is under way: see Vehicle)
            return how + "\n" + (xr ? "click <b>" + Controls.GetOff.Name(true) + "</b> to get off" + (drive != null && flies ? ", once you are down" : "")
                                    : "hold <b>" + Controls.LookHold.Name(false) + "</b> to look · " + (drive != null ? "stop and " : "") + "hold <b>" + Controls.GetOff.Name(false) + "</b> to get off");
        }

        string B(Control control) => "<b>" + control.Name(Xr) + "</b>";

        void OfferFold()
        {
            if (_folds >= TeachFolds || _fold != null || Terminal.Collapsed || ImagineApp.Quiet || Silent()) return;
            _folds++;
            _fold = Callout.Show(Terminal.transform, Terminal.FoldHintAnchor, 0f,
                B(Controls.Fold) + " tucks the terminal away", TerminalText, 8f);
            SessionLog.Write("hint", "what", "fold");
        }

        /// <summary>Something they asked for waits to be taken.</summary>
        public void Given(Prop prop)
        {
            if (_takes >= TeachTakes || prop == null || ImagineApp.Quiet || Silent()) return;
            string text = "hold " + (Xr ? "the " + B(Controls.GripR) : "<b>" + Controls.GripR.Name(false) + " / " + Controls.GripL.Name(false) + "</b>") + " to take it · release to drop or throw";
            _take[prop] = Callout.Show(prop.transform, Vector3.zero, -0.13f, text, HandText, 0f);
            SessionLog.Write("hint", "what", "take", "asset", prop.Def.Id);
        }

        void OnGrabbed(Prop prop, bool right)
        {
            if (_take.TryGetValue(prop, out Callout waiting))
            {
                if (waiting != null) waiting.Dismiss();
                _take.Remove(prop);
            }
            if (!prop.Given) return;
            _takes++;
            if (_uses >= TeachUses || ImagineApp.Quiet || Silent()) return;
            _uses++;
            if (_use != null) _use.Dismiss();
            string text = "keep " + B(Controls.Grip(right)) + " held" + (prop.Def.Tool ? " · <b>" + Controls.Uses(Xr, right) + "</b> uses" : "") + " · release to drop or throw";
            _use = Callout.Show(right ? Rig.RightHand : Rig.LeftHand, Vector3.zero, 0.13f, text, HandText, 7f);
            SessionLog.Write("hint", "what", "use", "asset", prop.Def.Id);
        }
    }
}
