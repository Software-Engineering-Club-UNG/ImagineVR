using System;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Shows where the goal is (#262): over it and how many metres off, as long as it is in view, and else an arrow at that edge of the view. The mark stands still in the
    /// world and the arrow stands still in the view; neither lags behind the head or sways, and what changes comes and goes softly.
    /// </summary>
    public sealed class GoalMark : MonoBehaviour
    {
        // the part of the view, in degrees from its middle, in which the goal counts as seen: the arrow is at the edge of that
        const float Side = 30f, Up = 21f;
        // seen a little further out once it is seen, and a little further in once it is not; and a short look aside brings no arrow
        const float Slack = 0.08f, Aside = 0.4f;
        // near enough to need no mark, and gone from there again, in metres to its nearest side
        const float There = 1.5f, Away = 2.5f;
        // it is as big to the eye at any distance, and no further off than what the eyes tell apart. Nearer than `Nearest` something is before their face
        // The arrow is a little further off than the terminal ever is: that hides it, and it never lies over what they read
        const float Farthest = 20f, Nearest = 0.7f, Reach = 2.6f, Size = 0.021f, ArrowSize = 0.034f;
        // bright when it is new, and then quiet
        const float New = 5f, Bright = 1f, Quiet = 0.6f;
        internal const string Colour = "#FFD98A";      // as the words of the objective are on the Hud

        Rig _rig;
        Func<bool> _may;
        Sign _mark, _arrow;
        World _world;
        string _name;
        bool _sees = true, _there, _right = true;
        float _since, _lost, _depth = Farthest, _reach = Reach, _says;

        /// <param name="may">Whether it may be seen now; null: always.</param>
        public void Init(Rig rig, Func<bool> may = null) { (_rig, _may) = (rig, may); }

        /// <summary>What is up: the words over the goal, or null.</summary>
        public string Shown => _mark != null && _mark.Up ? _mark.Says : null;
        /// <summary>Which way the arrow points, in degrees round from the right, or null when there is none.</summary>
        public float? Points => _arrow != null && _arrow.Up ? _arrow.At.localEulerAngles.z : (float?)null;
        /// <summary>For checks.</summary>
        public Transform Mark => _mark?.At;
        public Transform Arrow => _arrow?.At;

        void LateUpdate()
        {
            World world = World.Instance;
            Transform head = _rig != null ? _rig.Head : null;
            bool up = false, seen = false;
            Bounds at = default;
            if (world != null && head != null && world.Font != null && !ImagineApp.Quiet && !ImagineApp.Typing && (_may == null || _may()))
                up = world.Play.Goal.Find(out at);
            float now = Time.time;
            if (!up) _name = null;
            else
            {
                Vector3 eyes = head.position;
                float off = Vector3.Distance(at.ClosestPoint(eyes), eyes);
                if (world != _world || world.Play.Mark != _name)
                {
                    (_world, _name, _since, _says, _lost, _there, _depth) = (world, world.Play.Mark, now, 0f, now - Aside, false, Farthest);
                    _sees = Seen(head, Over(at, eyes), 1f);
                }
                _there = off < (_there ? Away : There);
                up = !_there;
                if (up)
                {
                    Vector3 over = Over(at, eyes);
                    seen = Seen(head, over, _sees ? 1f + Slack : 1f - Slack);
                    if (seen != _sees) (_sees, _lost, _since) = (seen, now, now);
                    if (seen) Stands(at, eyes, over, off, now);
                    else if (now - _lost >= Aside) Leads(head, over);
                }
            }
            Fade(_mark, up && seen, now);
            Fade(_arrow, up && !seen && now - _lost >= Aside, now);
        }

        /// <summary>Where the mark belongs: over it, clear of it to the eye. Of something tall not up at its top, where nobody looks, but a little above the eyes.</summary>
        internal static Vector3 Over(Bounds at, Vector3 eyes)
        {
            Vector3 middle = at.center;
            float far = new Vector2(middle.x - eyes.x, middle.z - eyes.z).magnitude;
            middle.y = Mathf.Min(at.max.y + Mathf.Max(0.3f, far * 0.07f), Mathf.Max(eyes.y, at.min.y) + far * 0.18f);
            return middle;
        }

        /// <summary>The view without its tilt to the side.</summary>
        static Quaternion Level(Transform head, out Vector3 side, out Vector3 ahead)
        {
            side = Vector3.ProjectOnPlane(head.right, Vector3.up);
            side = side.sqrMagnitude > 1e-4f ? side.normalized : head.right;
            ahead = Vector3.ProjectOnPlane(head.forward, side).normalized;
            return Quaternion.LookRotation(ahead, Vector3.Cross(ahead, side));
        }

        static bool Seen(Transform head, Vector3 place, float part)
        {
            Vector3 seen = Quaternion.Inverse(Level(head, out _, out _)) * (place - head.position);
            return seen.z > 0f && Round(Mathf.Atan2(seen.x, seen.z) * Mathf.Rad2Deg, Mathf.Atan2(seen.y, seen.z) * Mathf.Rad2Deg, Side, Up) <= part;
        }

        /// <summary>
        /// Which way an arrow points to a place out of view, in degrees round from the right. It goes by the way they would turn round, and not over their head. `way`: the
        /// direction, in the head's own space, of that edge of a view so many degrees wide and high from its middle. `right`: on which side it was last, and is now.
        /// </summary>
        internal static float Turn(Transform head, Vector3 place, float wide, float high, ref bool right, out Vector3 way)
        {
            Quaternion level = Level(head, out Vector3 side, out Vector3 ahead);
            Vector3 to = place - head.position;
            float x = Mathf.Atan2(Vector3.Dot(to, side), Vector3.Dot(to, Vector3.Cross(side, Vector3.up))) * Mathf.Rad2Deg;
            float y = Mathf.Atan2(to.y, new Vector2(to.x, to.z).magnitude) * Mathf.Rad2Deg - Mathf.Asin(Mathf.Clamp(ahead.y, -1f, 1f)) * Mathf.Rad2Deg;
            // straight behind them it stays on the side where it was
            if (Mathf.Abs(x) < 160f) right = x >= 0f;
            else x = right ? Mathf.Abs(x) : -Mathf.Abs(x);
            float round = Mathf.Max(Round(x, y, wide, high), 0.01f);
            (x, y) = (x / round, y / round);
            way = Quaternion.Inverse(head.rotation) * (level * (Quaternion.Euler(-y, x, 0f) * Vector3.forward));
            return Mathf.Atan2(y, x) * Mathf.Rad2Deg;
        }

        static float Round(float x, float y, float wide, float high) => Mathf.Sqrt(x * x / (wide * wide) + y * y / (high * high));

        void Stands(Bounds at, Vector3 eyes, Vector3 over, float off, float now)
        {
            if (_mark == null || _mark.Lost) _mark = new Sign("Goal", transform, _world.Font);
            Vector3 to = over - eyes;
            float length = Mathf.Max(to.magnitude, 0.01f), clear = length;
            to /= length;
            // before the thing itself, if it is so tall that the mark would be in it, and before whatever hides it
            if (at.IntersectRay(new Ray(eyes, to), out float into) && into > 0f) clear = Mathf.Min(clear, into - 0.2f);
            clear = Mathf.Clamp(Clear(eyes, to, clear), Nearest, Farthest);
            // (it is on the line to the goal all the time: only how far off the eyes take it to be changes, and that softly)
            _depth = _mark.Up ? 1f / Mathf.Lerp(1f / _depth, 1f / clear, 1f - Mathf.Exp(-Time.deltaTime * 6f)) : clear;
            Transform mark = _mark.At;
            mark.position = eyes + to * _depth;
            mark.rotation = Quaternion.LookRotation(to, Vector3.up);
            mark.localScale = Vector3.one * (_depth * Size / Em);
            if (now < _says) return;
            _says = now + 0.25f;
            string words = Metres(off) + "\n<size=80%>\u25BC</size>";
            _mark.Say(words);
        }

        public static string Metres(float off) => (off < 100f ? Mathf.Max(1, Mathf.RoundToInt(off)) : Mathf.RoundToInt(off / 10f) * 10) + " m";

        void Leads(Transform head, Vector3 over)
        {
            float turned = Turn(head, over, Side, Up, ref _right, out Vector3 way);
            if (_arrow == null || _arrow.Lost) _arrow = new Sign("Way to the goal", transform, _world.Font, "\u25B6");
            Transform arrow = _arrow.At;
            if (arrow.parent != head) arrow.SetParent(head, false);
            float clear = Mathf.Clamp(Clear(head.position, head.rotation * way, Reach), Nearest * 0.7f, Reach);
            _reach = _arrow.Up ? Mathf.Lerp(_reach, clear, 1f - Mathf.Exp(-Time.deltaTime * 6f)) : clear;
            arrow.localPosition = way * _reach;
            arrow.localRotation = Quaternion.LookRotation(way) * Quaternion.Euler(0f, 0f, turned);
            arrow.localScale = Vector3.one * (_reach * ArrowSize / Em);
        }

        static readonly RaycastHit[] Between = new RaycastHit[32];

        /// <summary>
        /// How far that way nothing is in between, up to `far`. Their own hands, what they hold and what they ride go along with them and are not in between: a mark before the
        /// windscreen would be seen double by eyes that look at what is far off.
        /// </summary>
        float Clear(Vector3 from, Vector3 way, float far)
        {
            float clear = far;
            for (int n = Physics.RaycastNonAlloc(from, way, Between, far, ~0, QueryTriggerInteraction.Ignore); n-- > 0;)
            {
                Collider it = Between[n].collider;
                if (Between[n].distance - 0.15f >= clear || it.transform.IsChildOf(_rig.transform) || _world.Ridden != null && it.transform.IsChildOf(_world.Ridden.transform)) continue;
                Prop prop = it.GetComponentInParent<Prop>();
                if (prop == null || !prop.Held) clear = Between[n].distance - 0.15f;
            }
            return clear;
        }

        const float Em = 0.1f;      // the height of the type as it is made

        /// <summary>A few words with a dark rim, which is a thicker copy of them behind: an outline of the type's own is left out of a built app, since no material there asks for it.</summary>
        sealed class Sign
        {
            readonly TextMeshPro _words, _rim;
            public Transform At => _words.transform;
            /// <summary>What it hung from is gone, and it with that.</summary>
            public bool Lost => _words == null;
            public bool Up => _words != null && _words.gameObject.activeSelf;
            public string Says => _words.text;
            public float Alpha { get; private set; }

            public Sign(string name, Transform under, TMP_FontAsset font, string says = "")
            {
                _words = Write(name, under, font, Pal.Hex(Colour));
                _rim = Write("Rim", _words.transform, font, new Color(0.04f, 0.05f, 0.08f));
                _rim.transform.localPosition = new Vector3(0f, 0f, 0.01f);
                _rim.fontMaterial.SetFloat(ShaderUtilities.ID_FaceDilate, 0.7f);
                _rim.UpdateMeshPadding();
                Say(says);
                Fade(0f);
            }

            static TextMeshPro Write(string name, Transform under, TMP_FontAsset font, Color color)
            {
                TextMeshPro words = new GameObject(name).AddComponent<TextMeshPro>();
                words.transform.SetParent(under, false);
                words.font = font;
                words.fontSize = Em * 10f;
                words.alignment = TextAlignmentOptions.Center;
                words.textWrappingMode = TextWrappingModes.NoWrap;
                words.overflowMode = TextOverflowModes.Overflow;
                words.color = color;
                var looks = words.GetComponent<MeshRenderer>();
                looks.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                looks.receiveShadows = false;
                return words;
            }

            public void Say(string says) { if (_words.text != says) _words.text = _rim.text = says; }

            public void Fade(float to)
            {
                if (_words == null) return;
                Alpha = _words.alpha = _rim.alpha = to;
                if (_words.gameObject.activeSelf != to > 0f) _words.gameObject.SetActive(to > 0f);
            }

            public void Go() { if (_words != null) Destroy(_words.gameObject); }
        }

        void Fade(Sign sign, bool shows, float now)
        {
            if (sign == null) return;
            float want = !shows ? 0f : now - _since < New ? Bright : Quiet;
            float to = Mathf.MoveTowards(sign.Alpha, want, Time.deltaTime * (shows && sign.Alpha > want ? 0.5f : 4f));
            if (to != sign.Alpha) sign.Fade(to);
        }

        void OnDisable()
        {
            _mark?.Fade(0f);
            _arrow?.Fade(0f);
            _name = null;
        }

        void OnDestroy()
        {
            _mark?.Go();
            _arrow?.Go();
        }
    }
}
