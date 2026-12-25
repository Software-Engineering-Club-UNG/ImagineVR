using System;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Says beside a switch that an empty hand points at what to do with it, or in a word why nothing would come of it: not yet, locked, used up (#261).
    /// Never what is missing: to find that out is the puzzle. What no rule names stays unmarked. It only looks (World.PointedPress), so nothing goes off
    /// and nothing is used up by it.
    /// </summary>
    public sealed class PressHint : MonoBehaviour
    {
        // it doesn't flash up while a hand sweeps over something, nor flicker when a hand isn't quite still or something is ready again at once
        const float After = 0.15f, Leaves = 0.2f, Settles = 0.35f;
        const float Above = 0.07f, Tall = 0.6f, Before = 0.12f, Strays = 0.4f;

        Rig _rig;
        Func<bool, bool> _may;
        World _world;
        Callout _label;
        Transform _at;
        int _about;
        float _since, _seen, _changed;
        Rules.Press _says, _next;

        /// <param name="may">Whether that hand (true: the right one) could press something now.</param>
        public void Init(Rig rig, Func<bool, bool> may) { (_rig, _may) = (rig, may); }

        /// <summary>What is up, as the label says it (rich text), or null.</summary>
        public string Shown => _label != null ? _label.Said : null;

        void Update()
        {
            World world = World.Instance;
            float now = Time.time;
            int about = 0;
            Rules.Press state = Rules.Press.None;
            RaycastHit hit = default;
            bool right = true;
            if (_rig != null && world != null && world.Rules.Count > 0 && !ImagineApp.Quiet && !ImagineApp.Typing)
                foreach (bool r in Hands)
                {
                    Grabber hand = r ? _rig.RightGrabber : _rig.LeftGrabber;
                    if (hand == null || hand.Held != null || !_may(r)) continue;
                    Rules.Press would = world.PointedPress(hand.transform, out Rules.Subject subject, out RaycastHit there, 0f, true);
                    int number = would == Rules.Press.None ? 0 : World.NumberOf(subject);
                    // (of two, the one that is spoken of already)
                    if (number != 0 && (about == 0 || number == _about)) (about, state, hit, right) = (number, would, there, r);
                }

            if (about == 0)
            {
                if (_about != 0 && (now - _seen > Leaves || world != _world)) Put();
                return;
            }
            _seen = now;
            if (about != _about || world != _world)
            {
                Put();
                (_about, _world, _since, _says, _next) = (about, world, now, state, state);
            }
            if (state != _next) (_next, _changed) = (state, now);
            if (_next != _says && (_label == null || now - _changed > Settles))
            {
                _says = _next;
                if (_label != null) _label.Reword(Words(_says, _rig.XrActive, right));
            }
            Stand(hit, _rig.Head);
            if (_label != null || now - _since < After) return;
            _label = Callout.Show(_at, Vector3.zero, 0f, Words(_says, _rig.XrActive, right), Hints.HandText, 0f);
            if (_label != null) _label.ByDistance = true;
            SessionLog.Write("hint", "what", "press", "comes_to", _says.ToString().ToLowerInvariant());
        }

        static readonly bool[] Hands = { true, false };

        /// <summary>Over something small, which it goes along with; at something big near where the hand points, and there it stays as long as that is about the same place.</summary>
        void Stand(in RaycastHit hit, Transform head)
        {
            if (_at == null)
            {
                _at = new GameObject("Pressed here").transform;
                _at.SetParent(transform, false);
            }
            Bounds all = hit.collider.bounds;
            bool small = all.max.y - hit.point.y < Tall && all.size.x < Tall * 2f && all.size.z < Tall * 2f;
            Vector3 to = small ? new Vector3(all.center.x, all.max.y + Above, all.center.z)
                : hit.point + Vector3.up * Before + (head != null ? (head.position - hit.point).normalized * Before : Vector3.zero);
            if (small || _label == null || (to - _at.position).sqrMagnitude > Strays * Strays) _at.position = to;
        }

        void Put()
        {
            if (_label != null) _label.Dismiss();
            // (what goes away stays where it was: the next one has a place of its own)
            if (_label != null && _at != null) { Destroy(_at.gameObject, 1f); _at = null; }
            _label = null;
            _about = 0;
        }

        void OnDisable() { Put(); }

        public static string Words(Rules.Press press, bool xr, bool right) => press switch
        {
            Rules.Press.Works => "<b>" + Controls.Pull(xr, right) + "</b>",
            Rules.Press.Soon => Terminal.Tag(Terminal.Text, "Not yet"),
            Rules.Press.Locked => Terminal.Tag(Terminal.Text, "Locked"),
            _ => Terminal.Tag(Terminal.Text, "Used up")
        };
    }
}
