using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The game as the user sees it: a strip low in their view that follows their gaze lazily (what
    /// to do, the counters that have labels, their health), banners for moments, scoreboards that
    /// stand in the world, bubbles over people who speak, and fades.
    ///
    /// Nothing here is locked to the head: a panel glued to the face is uncomfortable in a headset.
    /// On foot the strip drifts after the gaze the way the terminal does; in a ride it stands where
    /// an instrument would, clear of the ride's body (see <see cref="RideView"/>). Everything faces
    /// the user, and a name is never parted from its value.
    /// </summary>
    public sealed class Hud : MonoBehaviour
    {
        public Transform Head;
        public TMP_FontAsset Font;
        public PlaySystem Play;
        public World World;

        GameObject _strip, _banner, _subtitle;
        TextMeshPro _stripText, _bannerText, _subtitleText;
        Material _stripPanel;
        Transform _stripBack;
        float _bannerUntil, _bannerShown, _subtitleUntil, _dirtyAt = -1f, _awaySince = -1f;
        bool _dirty = true;
        List<string> _only;
        Comfort _fade;
        float _fadeUntil, _fadeSeconds, _hurtUntil;
        readonly Dictionary<string, (GameObject root, TextMeshPro text, string title, List<string> show)> _boards = new Dictionary<string, (GameObject, TextMeshPro, string, List<string>)>();
        readonly Dictionary<string, Callout> _bubbles = new Dictionary<string, Callout>();

        // the strip: its size, and in a ride, where it stands in the ride's own frame
        const float Reading = 1.25f, BelowAhead = 16f, Widest = 0.9f;
        const float Instrument = 0.8f, Narrow = 0.75f, Closest = 0.45f;      // in a ride it is smaller and narrower, to leave the way ahead clear
        Vector2 _stripSize = new Vector2(0.6f, 0.2f);
        float _bannerAway = 2.2f, _subtitleAway = 1.8f;
        Transform _body;
        RideView _view;
        AssetDef _shape;
        Vector3 _eye, _seen, _spot;       // the eye in the rig; over the body at rest; and from there to the strip
        float _spotAway, _lookedAt, _shrink = 1f, _free = 1f, _clear = 1f;
        Vector3 _checkedEye, _checkedAt;
        Quaternion _checkedTurn;
        bool _respot, _riding;
        Vector3 _rode;

        /// <summary>True while the strip is drawn over the ride, whose body is right up in the rider's face. For checks.</summary>
        public bool OnTop { get; private set; }
        static readonly int PanelDepth = Shader.PropertyToID("_ZTest"), TextDepth = Shader.PropertyToID("unity_GUIZTestMode");

        void DrawOnTop(bool on)
        {
            if (on == OnTop) return;
            OnTop = on;
            var test = (float)(on ? UnityEngine.Rendering.CompareFunction.Always : UnityEngine.Rendering.CompareFunction.LessEqual);
            Material text = _stripText.fontMaterial;      // its own copy, made once
            _stripPanel.SetFloat(PanelDepth, test);
            text.SetFloat(TextDepth, test);
            _stripPanel.renderQueue = on ? 4000 : -1;
            text.renderQueue = on ? 4001 : -1;
        }

        /// <summary>The strip of counters. For checks.</summary>
        public Transform Strip => _strip.transform;

        public void Build(Transform head, TMP_FontAsset font, PlaySystem play, World world)
        {
            Head = head;
            Font = font;
            Play = play;
            World = world;
            _strip = Panel("HudStrip", 0.9f, out _stripText, out _stripPanel, out _stripBack);
            _stripText.fontSize = 0.55f;
            _strip.SetActive(false);
            _banner = new GameObject("HudBanner");
            _banner.transform.SetParent(transform, false);
            _bannerText = Text(_banner.transform, 1.6f, TextAlignmentOptions.Center);
            _bannerText.rectTransform.sizeDelta = new Vector2(3.2f, 1f);
            _bannerText.textWrappingMode = TextWrappingModes.Normal;
            _banner.SetActive(false);
            _subtitle = new GameObject("HudSubtitle");
            _subtitle.transform.SetParent(transform, false);
            _subtitleText = Text(_subtitle.transform, 0.55f, TextAlignmentOptions.Center);
            _subtitleText.rectTransform.sizeDelta = new Vector2(2.4f, 0.6f);
            _subtitleText.textWrappingMode = TextWrappingModes.Normal;
            _subtitleText.color = new Color(1f, 0.95f, 0.8f);
            _subtitle.SetActive(false);
            if (head != null) _fade = Comfort.Create(head);
        }

        /// <summary>What it has put before their eyes goes with it: play with a Mac makes another of these for each world, and a fade that the old one had begun would never end.</summary>
        void OnDestroy()
        {
            if (_fade != null) Destroy(_fade.gameObject);
            if (_stripPanel != null) Destroy(_stripPanel);
            foreach (var board in _boards.Values) Unmake(board.root);
        }

        static void Unmake(GameObject board)
        {
            if (board == null) return;
            foreach (MeshRenderer each in board.GetComponentsInChildren<MeshRenderer>(true)) if (each.sharedMaterial != null && each.sharedMaterial.name == "Board") Destroy(each.sharedMaterial);
            Destroy(board);
        }

        TextMeshPro Text(Transform parent, float size, TextAlignmentOptions align)
        {
            var go = new GameObject("Text");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, 0f, -0.003f);
            var tmp = go.AddComponent<TextMeshPro>();
            tmp.font = Font;
            tmp.fontSize = size;
            tmp.alignment = align;
            tmp.richText = true;
            tmp.color = Color.white;
            var r = go.GetComponent<MeshRenderer>();
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return tmp;
        }

        GameObject Panel(string name, float width, out TextMeshPro text, out Material panel, out Transform back)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            text = Text(go.transform, 0.5f, TextAlignmentOptions.Left);
            text.rectTransform.sizeDelta = new Vector2(width, 0.2f);
            text.textWrappingMode = TextWrappingModes.Normal;
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "Back";
            Destroy(quad.GetComponent<Collider>());
            quad.transform.SetParent(go.transform, false);
            back = quad.transform;
            panel = new Material(Shader.Find("ImagineVR/Panel")) { name = name };
            panel.SetFloat("_TitleHeight", 0f);
            panel.SetColor("_GlowColor", Pal.Hex(Terminal.Accent));
            var mr = quad.GetComponent<MeshRenderer>();
            mr.sharedMaterial = panel;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return go;
        }

        void SizePanel(Transform back, Material panel, Vector2 size)
        {
            float pad = 0.035f;
            back.localScale = new Vector3(size.x + pad * 2f, size.y + pad * 2f, 1f);
            panel.SetVector("_Size", new Vector4(size.x + pad * 2f, size.y + pad * 2f, 0f, 0f));
            panel.SetFloat("_Radius", 0.03f);
            panel.SetFloat("_Border", 0.0025f);
        }

        // ------------------------------------------------------------------ what the play layer says

        public void Changed() { _dirty = true; }

        public void ShowOnly(List<string> names) { _only = names != null && names.Count > 0 ? names : null; _dirty = true; }

        public void Banner(string text, float seconds, Color? color)
        {
            if (_bannerText == null) return;
            _bannerText.text = text;
            _bannerText.color = color ?? new Color(1f, 0.92f, 0.6f);
            _bannerUntil = Time.time + Mathf.Clamp(seconds, 0.5f, 15f);
            _bannerShown = Time.time;
            _banner.SetActive(true);
            _bannerAway = Away(_bannerText, 3.2f, 2.2f, 0.25f);
            PlaceInFront(_banner.transform, _bannerAway, 0.25f * _bannerAway / 2.2f, true);
        }

        public void Speech(string id, string text, Transform speaker)
        {
            if (speaker != null)
            {
                float lift = 0.5f;
                Creature c = speaker.GetComponent<Creature>();
                if (c != null) lift = c.Height + 0.35f;
                if (id != null && _bubbles.TryGetValue(id, out Callout old) && old != null) old.Dismiss();
                Callout bubble = Callout.Show(speaker, Vector3.zero, lift, string.Join("\n", Terminal.Wrap(text, 36)), 0.6f, Mathf.Clamp(text.Length * 0.07f, 2.5f, 8f));
                if (bubble != null) bubble.ByDistance = true;
                if (id != null) _bubbles[id] = bubble;
                return;
            }
            // the narrator, or someone not to be seen: words low in the view, as subtitles
            if (_subtitleText == null) return;
            _subtitleText.text = "<i>" + text + "</i>";
            _subtitleUntil = Time.time + Mathf.Clamp(text.Length * 0.075f, 3f, 10f);
            _subtitle.SetActive(true);
            _subtitleAway = Away(_subtitleText, 2.4f, 1.8f, -0.45f);
            _subtitle.transform.localScale = Vector3.one * (_subtitleAway / 1.8f);
            PlaceInFront(_subtitle.transform, _subtitleAway, -0.45f * _subtitleAway / 1.8f, true);
        }

        public void Board(string id, Vector3 at, Quaternion facing, float size, string title, List<string> show)
        {
            if (_boards.TryGetValue(id, out var old)) Unmake(old.root);
            var root = new GameObject("Board_" + id);
            root.transform.SetParent(World != null ? World.transform : transform, false);
            root.transform.SetPositionAndRotation(at, facing);     // writing is read along its own forward, so that is the way the user looked
            float w = 1.6f * size, h = 0.9f * size;
            TextMeshPro text = Text(root.transform, 0.9f * size, TextAlignmentOptions.Center);
            text.rectTransform.sizeDelta = new Vector2(w, h);
            text.textWrappingMode = TextWrappingModes.Normal;
            // it is read from the other end of a lane: as large as what it says leaves room for
            (text.enableAutoSizing, text.fontSizeMin, text.fontSizeMax) = (true, 0.6f * size, 3.2f * size);
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(quad.GetComponent<Collider>());
            quad.transform.SetParent(root.transform, false);
            quad.transform.localPosition = new Vector3(0f, 0f, 0.01f);
            quad.transform.localScale = new Vector3(w + 0.1f, h + 0.1f, 1f);
            var panel = new Material(Shader.Find("ImagineVR/Panel")) { name = "Board" };
            panel.SetVector("_Size", new Vector4(w + 0.1f, h + 0.1f, 0f, 0f));
            panel.SetFloat("_TitleHeight", 0f);
            panel.SetFloat("_Radius", 0.05f * size);
            panel.SetFloat("_Border", 0.01f * size);
            panel.SetColor("_GlowColor", Pal.Hex(Terminal.Accent));
            quad.GetComponent<MeshRenderer>().sharedMaterial = panel;
            _boards[id] = (root, text, title, show);
            _dirty = true;
        }

        public void Fade(float seconds, Color color)
        {
            if (_fade == null) return;
            _fadeSeconds = Mathf.Clamp(seconds, 0.2f, 6f);
            _fadeUntil = Time.time + _fadeSeconds;
        }

        public void Hurt(Vector3 from) { _hurtUntil = Time.time + 0.25f; }

        public void Clear()
        {
            foreach (var b in _boards.Values) Unmake(b.root);
            _boards.Clear();
            foreach (Callout c in _bubbles.Values) if (c != null) c.Dismiss();
            _bubbles.Clear();
            _only = null;
            if (_banner != null) _banner.SetActive(false);
            if (_subtitle != null) _subtitle.SetActive(false);
            _dirty = true;
        }

        // ------------------------------------------------------------------ every frame

        void PlaceInFront(Transform t, float distance, float up, bool face)
        {
            if (Head == null) return;
            Vector3 look = Head.forward;
            look.y = 0f;
            if (look.sqrMagnitude < 0.01f) look = Vector3.forward;
            look.Normalize();
            t.position = Head.position + look * distance + Vector3.up * up;
            if (face) t.rotation = Quaternion.LookRotation(t.position - Head.position);
        }

        void Update()
        {
            if (Play == null || Head == null) return;
            float now = Time.time;

            if (_banner.activeSelf)
            {
                float age = now - _bannerShown, left = _bannerUntil - now;
                float pop = Ease.OutBack(Mathf.Clamp01(age / 0.25f));
                _banner.transform.localScale = Vector3.one * (_bannerAway / 2.2f) * (left < 0.4f ? Mathf.Clamp01(left / 0.4f) : pop);
                Follow(_banner.transform, _bannerAway, 0.25f * _bannerAway / 2.2f, 4f);
                if (left <= 0f) _banner.SetActive(false);
            }
            if (_subtitle.activeSelf)
            {
                Follow(_subtitle.transform, _subtitleAway, -0.45f * _subtitleAway / 1.8f, 3f);
                if (now > _subtitleUntil) _subtitle.SetActive(false);
            }

            if (_fade != null)
            {
                float amount = 0f;
                if (now < _fadeUntil) { float t = 1f - (_fadeUntil - now) / _fadeSeconds; amount = Mathf.Sin(Mathf.Clamp01(t) * Mathf.PI); }
                if (now < _hurtUntil) amount = Mathf.Max(amount, 0.35f * (_hurtUntil - now) / 0.25f);
                _fade.Fade(amount);
                _fade.Set(0f, Time.unscaledDeltaTime);      // (nobody else does that for this one: without it nothing is ever seen of a fade)
            }

            if (_dirty && now >= _dirtyAt)
            {
                _dirty = false;
                _dirtyAt = now + 0.1f;
                Redraw();
            }
        }

        // after whatever is ridden has moved, so the strip never trails a frame behind it
        void LateUpdate() { Place(); }

        /// <summary>Stands everything where it goes now that the ride has moved. Public for pictures taken between frames.</summary>
        public void Place()
        {
            if (Play == null || Head == null) return;
            Carry();
            if (!_strip.activeSelf) return;
            Vehicle ride = World != null ? World.Vehicle : null;
            Transform body = ride != null ? ride.Body : null;
            AssetDef shape = ride != null ? ride.Def : null;
            if (body != _body || shape != _shape)
            {
                _body = body;
                _shape = shape;      // (what is ridden may be made again under them)
                _view = null;
                _free = _clear = 1f;
                DrawOnTop(false);
                _dirty = true;      // the width differs
                if (body == null) Settle();
            }
            if (body != null) Mounted(ride.transform, body, ride.BodyRest, ride.Def != null ? ride.Def.Parts : null, Time.time);
            else Drift(Time.time);
        }

        /// <summary>A ride takes the messages with it: drifting after the gaze alone, they were left far behind a jet.</summary>
        void Carry()
        {
            Vehicle ride = World != null ? World.Vehicle : null;
            if (ride == null || !ride.Riding) { _riding = false; return; }
            Vector3 at = ride.transform.position;
            if (_riding)
            {
                _banner.transform.position += at - _rode;
                _subtitle.transform.position += at - _rode;
            }
            _riding = true;
            _rode = at;
        }

        /// <summary>In a ride: the strip stands still beside the rider, where nothing of the body is in the way however it leans.</summary>
        public void Mounted(Transform frame, Transform body, Vector3 rest, IReadOnlyList<PartDef> parts, float now)
        {
            Vector3 eye = frame.InverseTransformPoint(Head.position);
            if (_view == null || (eye - _eye).sqrMagnitude > 0.015f && now - _lookedAt > 1f)
            {
                _eye = eye;
                _seen = eye - rest;
                _lookedAt = now;
                Lean(out float pitch, out float roll);
                _view = RideView.Of(body, _seen, parts, pitch, roll);
                _respot = true;
            }
            if (_respot)
            {
                _respot = false;
                _checkedAt = Vector3.positiveInfinity;      // a new spot is checked wherever it is
                _view.Find(_stripSize * Instrument, Reading, out Quaternion facing, out _spotAway, out _shrink);
                _spot = facing * Vector3.forward * _spotAway;
            }
            Vector3 at = frame.TransformPoint(_eye + _spot);
            _strip.transform.SetPositionAndRotation(at, Quaternion.LookRotation(at - frame.TransformPoint(_eye), frame.up));
            _strip.transform.localScale = Vector3.one * (Instrument * _shrink * _spotAway / Reading);
            KeepClear(body);
        }

        /// <summary>
        /// A body can swing further than any one spot allows for (a helicopter putting its nose
        /// down). Then the strip comes nearer along the same line of sight, so it looks the same and
        /// stays in front, and goes back as the body does. When that would bring it too near to
        /// read, it stays where it is and is drawn over the body instead.
        /// </summary>
        void KeepClear(Transform body)
        {
            Vector3 eye = body.InverseTransformPoint(Head.position);
            Vector3 middle = body.InverseTransformPoint(_stripBack.position);
            Vector3 across = body.InverseTransformVector(_stripBack.TransformVector(Vector3.right * 0.5f));
            Vector3 up = body.InverseTransformVector(_stripBack.TransformVector(Vector3.up * 0.5f));
            // looked at again only when the eye and the panel have moved against the body
            if ((eye - _checkedEye).sqrMagnitude > 0.000004f || (middle - _checkedAt).sqrMagnitude > 0.000004f || Quaternion.Angle(body.localRotation, _checkedTurn) > 0.1f)
            {
                _checkedEye = eye;
                _checkedAt = middle;
                _checkedTurn = body.localRotation;
                // (never nearer than can still be looked at)
                float away = Vector3.Distance(_strip.transform.position, Head.position);
                // a little more than the panel, so a body creeping up on a corner is caught in time
                float free = _view.Free(eye, middle, across * 1.08f, up * 1.12f);
                DrawOnTop(free * away < Closest && free < 1f);
                _free = OnTop ? 1f : free;
            }
            // in at once, out gently
            _clear = Mathf.Min(_free, Mathf.MoveTowards(_clear, 1f, Time.deltaTime));
            if (_clear >= 1f) return;
            _strip.transform.position = Head.position + (_strip.transform.position - Head.position) * _clear;
            _strip.transform.localScale *= _clear;
        }

        /// <summary>How far what is ridden pitches and leans as it is driven (see Drive.cs).</summary>
        void Lean(out float pitch, out float roll)
        {
            DriveModel model = World != null && World.Vehicle != null ? World.Vehicle.Model : null;
            pitch = 4f;
            roll = 7f;
            if (model == null) return;
            if (model.Kind == "bike") roll = 35f;
            else if (model.Flies)
            {
                pitch = 16f;
                roll = 22f;
            }
        }

        /// <summary>How far off a message can stand in a ride without going into its body.</summary>
        float Away(TextMeshPro text, float width, float reference, float up)
        {
            if (_view == null || _body == null) return reference;
            Vector2 size = text.GetPreferredValues(text.text, width, 0f);
            size.x = Mathf.Min(size.x, width);
            Vector3 look = Quaternion.Inverse(World.Vehicle.transform.rotation) * Head.forward;
            float yaw = Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg;
            float room = _view.Room(Quaternion.Euler(-Mathf.Atan2(up, reference) * Mathf.Rad2Deg, yaw, 0f), size, reference);
            return Mathf.Clamp(room, RideView.Nearest, reference);
        }

        /// <summary>On foot: how far off the strip goes (nearer before a wall), and how far below the eyes its middle is.</summary>
        float Stand(Vector3 look, out float drop)
        {
            float angle = BelowAhead * Mathf.Deg2Rad;
            drop = Reading * Mathf.Tan(angle) + _stripSize.y * 0.5f;
            float away = Reading;
            Vector3 to = look * Reading + Vector3.down * drop;
            float length = to.magnitude;
            if (Physics.Raycast(Head.position, to / length, out RaycastHit hit, length + 0.05f, ~0, QueryTriggerInteraction.Ignore) && hit.collider.attachedRigidbody == null)
                away = Mathf.Clamp(Reading * (hit.distance - 0.05f) / length, RideView.Nearest, Reading);
            drop *= away / Reading;
            return away;
        }

        /// <summary>Puts the strip straight in front, as when it first appears.</summary>
        void Settle()
        {
            Vector3 look = Head.forward;
            look.y = 0f;
            look = look.sqrMagnitude > 0.01f ? look.normalized : Vector3.forward;
            float away = Stand(look, out float drop);
            _strip.transform.localScale = Vector3.one * (away / Reading);
            PlaceInFront(_strip.transform, away, -drop, true);
            _awaySince = -1f;
        }

        void Follow(Transform t, float distance, float up, float rate)
        {
            Vector3 look = Head.forward;
            look.y = 0f;
            if (look.sqrMagnitude < 0.01f) return;
            Vector3 want = Head.position + look.normalized * distance + Vector3.up * up;
            t.position = Vector3.Lerp(t.position, want, 1f - Mathf.Exp(-Time.deltaTime * rate));
            t.rotation = Quaternion.LookRotation(t.position - Head.position);
        }

        /// <summary>The strip stays put while the user looks about, and comes round once they have settled on a new direction.</summary>
        void Drift(float now)
        {
            Vector3 to = _strip.transform.position - Head.position;
            Vector3 look = Head.forward;
            to.y = 0f;
            look.y = 0f;
            float off = to.sqrMagnitude > 0.001f && look.sqrMagnitude > 0.001f ? Vector3.Angle(to, look) : 180f;
            if (off > 35f) { if (_awaySince < 0f) _awaySince = now; }
            else _awaySince = -1f;
            float scale = _strip.transform.localScale.x, below = Head.position.y - _strip.transform.position.y;
            float level = (Reading * Mathf.Tan(BelowAhead * Mathf.Deg2Rad) + _stripSize.y * 0.5f) * scale;
            // walked away from, walked into, or left above or below
            bool far = to.magnitude > 2.5f || to.magnitude < 0.6f || Mathf.Abs(below - level) > 0.4f;
            if ((_awaySince > 0f && now - _awaySince > 0.8f) || far)
            {
                look = look.sqrMagnitude > 0.001f ? look.normalized : Vector3.forward;
                float away = Stand(look, out float drop);
                _strip.transform.localScale = Vector3.one * Mathf.Lerp(scale, away / Reading, 1f - Mathf.Exp(-Time.deltaTime * 5f));
                Follow(_strip.transform, away, -drop, 5f);
                if (off < 5f) _awaySince = -1f;
            }
            else _strip.transform.rotation = Quaternion.LookRotation(_strip.transform.position - Head.position);
        }

        void Redraw()
        {
            var sb = new StringBuilder();
            if (Play.Objective.Length > 0) sb.Append("<color=#FFD98A>").Append(Play.Objective).Append("</color>");
            var chips = new List<string>();
            foreach (var (name, label, value, fill) in Play.Shown())
            {
                if (_only != null && !_only.Contains(name)) continue;
                chips.Add(Whole(fill >= 0f ? label + " " + Bar(fill) : label + " <b>" + value + "</b>"));
            }
            // a gauge is several readings set apart by spaces: a short one is kept together, a long one
            // may go on to the next line, but only between readings
            if (Play.Gauge.Length > 0)
                foreach (string reading in Play.Gauge.Length <= 20 ? new[] { Play.Gauge } : Play.Gauge.Split(new[] { "   " }, System.StringSplitOptions.RemoveEmptyEntries))
                    chips.Add(Whole("<color=#8AD8FF>" + reading + "</color>"));
            if (Play.PlayerMax > 0f) chips.Insert(0, Whole("<color=#FF7A7A>Health</color> " + Bar(Play.PlayerHealth / Play.PlayerMax) + " " + Mathf.CeilToInt(Play.PlayerHealth)));
            if (chips.Count > 0)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(string.Join("   ", chips));
            }
            bool show = sb.Length > 0;
            if (show != _strip.activeSelf)
            {
                _strip.SetActive(show);
                if (show) { Settle(); _respot = true; }
            }
            if (show)
            {
                _stripText.text = sb.ToString();
                float widest = _body != null ? Narrow : Widest;
                foreach (string chip in chips) widest = Mathf.Max(widest, _stripText.GetPreferredValues(chip).x);
                Vector2 size = _stripText.GetPreferredValues(_stripText.text, widest, 0f);
                size.x = Mathf.Clamp(size.x, 0.3f, widest);
                _stripText.rectTransform.sizeDelta = size;
                _stripText.ForceMeshUpdate();
                SizePanel(_stripBack, _stripPanel, size);
                Vector2 outer = size + Vector2.one * 0.07f;
                // only a real change of size moves it: a ticking number must not make it hop about
                if (Mathf.Abs(outer.x - _stripSize.x) > 0.06f || Mathf.Abs(outer.y - _stripSize.y) > 0.03f)
                {
                    if (_body == null) _strip.transform.position += Vector3.down * ((outer.y - _stripSize.y) * 0.5f * _strip.transform.localScale.x);
                    _stripSize = outer;
                    _respot = true;
                }
            }
            foreach (var board in _boards.Values)
            {
                if (board.text == null) continue;
                var lines = new StringBuilder();
                if (!string.IsNullOrEmpty(board.title)) lines.Append("<b><color=#FFD98A>").Append(board.title).Append("</color></b>\n");
                foreach (string name in board.show ?? new List<string>())
                {
                    object v = Play.Var(name);
                    string value = Play.ClockFace(name) ?? (v is double d ? (Mathf.Abs((float)d - Mathf.Round((float)d)) < 0.01f ? Mathf.RoundToInt((float)d).ToString() : d.ToString("0.0")) : v.ToString());
                    lines.Append(Whole((Play.LabelOf(name) ?? name.Replace('_', ' ')).ToUpperInvariant() + "  <b>" + value + "</b>")).Append('\n');
                }
                board.text.text = lines.ToString().TrimEnd('\n');
            }
        }

        /// <summary>A name and its value are never put on different lines.</summary>
        static string Whole(string reading) => "<nobr>" + reading + "</nobr>";

        static string Bar(float fill)
        {
            int full = Mathf.Clamp(Mathf.RoundToInt(fill * 10f), 0, 10);
            return "<color=#7CFF8A>" + new string('|', full) + "</color><color=#555555>" + new string('|', 10 - full) + "</color>";
        }
    }
}
