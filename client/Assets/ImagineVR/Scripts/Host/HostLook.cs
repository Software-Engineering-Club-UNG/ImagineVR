using System;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ImagineVR
{
    /// <summary>The letters and colours of the host's screens: the terminal's, and those of the dawn behind them.</summary>
    public static class HostLook
    {
        public const int Layer = 5;      // UI
        /// <summary>How wide a letter is, for its size. They are all alike.</summary>
        public const float Advance = 0.6f;

        public static readonly Color
            Accent = Pal.Hex(Terminal.Accent), Text = Pal.Hex(Terminal.Text), Bright = Pal.Hex(Terminal.Bright), Green = Pal.Hex(Terminal.Green),
            Yellow = Pal.Hex(Terminal.Yellow), Red = Pal.Hex(Terminal.Red), Blue = Pal.Hex(Terminal.Blue),
            Dim = Pal.Hex("#A3AAB6"),       // lighter than the terminal's: there is a sky behind some of it
            Ink = Pal.Hex("#14100D"), Panel = Of("#0B0D12", 0.95f), Raised = Of("#1C212B", 0.96f), Edge = Pal.Hex("#39414E");

        public static Color Of(string hex, float alpha)
        {
            Color c = Pal.Hex(hex);
            c.a = alpha;
            return c;
        }

        static TMP_FontAsset _font;
        static TMP_FontAsset Font => _font != null ? _font : _font = Resources.Load<TMP_FontAsset>("Fonts/ImagineMono") ?? TMP_Settings.defaultFontAsset;

        /// <summary>A place in its parent, counted from the top left corner, down and to the right.</summary>
        public static RectTransform Place(Transform parent, string name, float x, float y, float width, float height)
        {
            var go = new GameObject(name, typeof(RectTransform)) { layer = Layer };
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            Move(rect, x, y, width, height);
            return rect;
        }

        public static void Move(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
        }

        /// <summary>Text that goes on in the next line where it is too wide, and ends in dots where there is no more room.</summary>
        public static TextMeshProUGUI Write(Transform parent, string name, float x, float y, float width, float height, float size, Color color, string text = "", TextAlignmentOptions align = TextAlignmentOptions.TopLeft)
        {
            var t = Place(parent, name, x, y, width, height).gameObject.AddComponent<TextMeshProUGUI>();
            t.font = Font;
            t.fontSize = size;
            t.color = color;
            t.alignment = align;
            t.textWrappingMode = TextWrappingModes.Normal;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.raycastTarget = false;
            t.text = text;
            return t;
        }

        /// <summary>How high it has to be for what it says, at the width it has.</summary>
        public static float Needs(TextMeshProUGUI text) => Mathf.Ceil(text.GetPreferredValues(text.text, text.rectTransform.sizeDelta.x, 0f).y);

        public static Box Block(Transform parent, string name, float x, float y, float width, float height, Color fill, float radius = 6f)
        {
            var box = Place(parent, name, x, y, width, height).gameObject.AddComponent<Box>();
            box.raycastTarget = false;
            box.Set(fill, Color.clear, 0f, radius);
            return box;
        }

        /// <summary>The terminal's cursor: a block of light the size of a letter.</summary>
        public static Box Cursor(Transform parent, float x, float y, float size, Color color)
        {
            Box box = Block(parent, "Cursor", x, y, size * 0.56f, size * 1.08f, color, 1.5f);
            box.Glow(new Color(color.r, color.g, color.b, 0.34f), size * 0.95f);
            return box;
        }

        /// <summary>How bright the cursor is: it breathes, once in a second and a half, and never goes on and off.</summary>
        public static float Breath(float seconds) => Mathf.Lerp(0.22f, 1f, 0.5f + 0.5f * Mathf.Cos(seconds * Mathf.PI * 2f / 1.5f));
    }

    /// <summary>
    /// Something that is said: a mark, and beside it the words. The mark and its colour only repeat what the words say. It is as high as
    /// the words need, and not there at all while there is nothing to say.
    /// </summary>
    public sealed class Notice
    {
        static readonly string[] Marks = { "○", "…", "✓", "○", "!", "✗" };
        static readonly Color[] Colours = { HostLook.Dim, HostLook.Blue, HostLook.Green, HostLook.Text, HostLook.Yellow, HostLook.Red };
        const float Beside = 26f;

        public static string Mark(Told.Kind kind) => Marks[(int)kind];
        public static Color Colour(Told.Kind kind) => Colours[(int)kind];

        readonly TextMeshProUGUI _mark, _words;

        public Notice(Transform parent, string name, float size = 15.5f)
        {
            _mark = HostLook.Write(parent, name + " mark", 0f, 0f, 24f, size * 1.4f, size, HostLook.Dim);
            _words = HostLook.Write(parent, name, 0f, 0f, 0f, 0f, size, HostLook.Text);
        }

        /// <summary>Says it there, and answers where the next thing may begin. With nothing to say that is where this would have been.</summary>
        public float Put(Told.Kind kind, string words, float x, float y, float width, float gap = 14f)
        {
            bool there = !string.IsNullOrEmpty(words);
            _mark.gameObject.SetActive(there);
            _words.gameObject.SetActive(there);
            if (!there) return y;
            _mark.text = Mark(kind);
            _mark.color = Colour(kind);
            _words.color = kind == Told.Kind.Wrong || kind == Told.Kind.Setup ? HostLook.Bright : HostLook.Text;
            _words.text = Terminal.Plain(words);
            HostLook.Move(_mark.rectTransform, x, y, Beside, _mark.rectTransform.sizeDelta.y);
            HostLook.Move(_words.rectTransform, x + Beside, y, width - Beside, 0f);
            float high = HostLook.Needs(_words);
            _words.rectTransform.sizeDelta = new Vector2(width - Beside, high);
            return y + high + gap;
        }
    }

    /// <summary>A box with round corners, a line about it if wanted, and light around that. All of it is one small mesh.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class Box : MaskableGraphic
    {
        const int Corner = 6;
        static readonly Vector2[] A = new Vector2[(Corner + 1) * 4], B = new Vector2[(Corner + 1) * 4];

        Color _fill, _edge, _glow;
        float _width, _radius, _spread;

        public void Set(Color fill, Color edge, float width, float radius)
        {
            if (fill == _fill && edge == _edge && width == _width && radius == _radius) return;
            _fill = fill; _edge = edge; _width = width; _radius = radius;
            SetVerticesDirty();
        }

        public void Glow(Color color, float spread)
        {
            if (color == _glow && spread == _spread) return;
            _glow = color; _spread = spread;
            SetVerticesDirty();
        }

        /// <summary>The outline, grown by so much.</summary>
        static void Outline(Vector2[] into, Rect r, float radius, float grown)
        {
            radius = Mathf.Min(radius, r.width * 0.5f, r.height * 0.5f);
            for (int c = 0; c < 4; c++)
            {
                var middle = new Vector2(c == 0 || c == 3 ? r.xMax - radius : r.xMin + radius, c < 2 ? r.yMax - radius : r.yMin + radius);
                for (int i = 0; i <= Corner; i++)
                {
                    float a = (c + i / (float)Corner) * Mathf.PI * 0.5f;
                    into[c * (Corner + 1) + i] = middle + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * Mathf.Max(0f, radius + grown);
                }
            }
        }

        static void Ring(VertexHelper vh, Color inner, Color outer)
        {
            int first = vh.currentVertCount, n = A.Length;
            for (int i = 0; i < n; i++)
            {
                vh.AddVert(A[i], inner, Vector4.zero);
                vh.AddVert(B[i], outer, Vector4.zero);
            }
            for (int i = 0; i < n; i++)
            {
                int a = first + i * 2, b = first + (i + 1) % n * 2;
                vh.AddTriangle(a, a + 1, b + 1);
                vh.AddTriangle(a, b + 1, b);
            }
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = GetPixelAdjustedRect();
            if (_spread > 0f && _glow.a > 0f)
            {
                const int Rings = 6;        // it falls off fast at first and then slowly, as light does
                Color At(int ring) => new Color(_glow.r, _glow.g, _glow.b, _glow.a * Mathf.Pow(1f - ring / (float)Rings, 2.6f));
                Outline(B, r, _radius, 0f);
                for (int i = 0; i < Rings; i++)
                {
                    Array.Copy(B, A, A.Length);
                    Outline(B, r, _radius, _spread * (i + 1) / Rings);
                    Ring(vh, At(i), At(i + 1));
                }
            }
            if (_fill.a > 0f)
            {
                Outline(A, r, _radius, 0f);
                int first = vh.currentVertCount;
                vh.AddVert(r.center, _fill, Vector4.zero);
                foreach (Vector2 p in A) vh.AddVert(p, _fill, Vector4.zero);
                for (int i = 0; i < A.Length; i++) vh.AddTriangle(first, first + 1 + i, first + 1 + (i + 1) % A.Length);
            }
            if (_width > 0f && _edge.a > 0f)
            {
                Outline(A, r, _radius, 0f);
                Outline(B, new Rect(r.x + _width, r.y + _width, r.width - 2f * _width, r.height - 2f * _width), _radius - _width, 0f);
                Ring(vh, _edge, _edge);
            }
        }
    }

    /// <summary>
    /// A button of the host's screens. The one that has the focus has a line about it, set off from it, and a mark before
    /// what it says, so that it is not told by its colour alone.
    /// </summary>
    public class HostButton : Button
    {
        Box _box, _ring;
        TextMeshProUGUI _mark;
        bool _leads;

        /// <summary>It has no mark of its own to show that a key would press it: what is in it has.</summary>
        protected void Unmarked() { _mark.gameObject.SetActive(false); }

        public TextMeshProUGUI Label { get; private set; }
        /// <summary>A line or more under what it says, where there is something to add.</summary>
        public TextMeshProUGUI Note { get; private set; }
        public Box Cursor { get; private set; }
        /// <summary>It is the one that a key would press, and it is seen to be.</summary>
        public bool Marked => _ring != null && _ring.gameObject.activeInHierarchy;

        /// <summary>`leads`: it is what this screen is for.</summary>
        public static HostButton Make(Transform parent, string label, float x, float y, float width, float height, float size, Action pressed, bool leads = false, bool small = false) =>
            Make<HostButton>(parent, label, x, y, width, height, size, pressed, leads, small);

        protected static T Make<T>(Transform parent, string label, float x, float y, float width, float height, float size, Action pressed, bool leads, bool small) where T : HostButton
        {
            RectTransform at = HostLook.Place(parent, label, x, y, width, height);
            Box box = at.gameObject.AddComponent<Box>();
            T b = at.gameObject.AddComponent<T>();
            b._leads = leads;
            b._box = box;
            b.targetGraphic = box;
            b._ring = HostLook.Block(at, "Focus", 0f, 0f, 0f, 0f, Color.clear, 10f);
            RectTransform ring = b._ring.rectTransform;
            ring.anchorMin = Vector2.zero;
            ring.anchorMax = Vector2.one;
            ring.offsetMin = new Vector2(-6f, -6f);
            ring.offsetMax = new Vector2(6f, 6f);
            b._ring.Set(Color.clear, HostLook.Bright, 2.5f, 11f);
            float letter = size * HostLook.Advance, line = size * 1.32f, top = (height - line) * 0.5f, before = small ? 14f : 24f, text = small ? before + letter * 1.4f : before + letter * 2f;
            b._mark = HostLook.Write(at, "Mark", before, top, letter * 2f, line, size, leads ? HostLook.Ink : HostLook.Accent, ">");
            b.Label = HostLook.Write(at, "Label", text, top, width - text - 8f, line, size, HostLook.Text, label);
            if (leads) b.Cursor = HostLook.Cursor(at, text + (label.Length + 0.35f) * letter, top + line * 0.1f, size, HostLook.Bright);
            b.onClick.AddListener(() => pressed());
            b.Dress(SelectionState.Normal);
            return b;
        }

        /// <summary>Another width, and as much more room for what it says.</summary>
        public virtual void Widen(float width)
        {
            var at = (RectTransform)transform;
            RectTransform label = Label.rectTransform;
            label.sizeDelta = new Vector2(width - label.anchoredPosition.x - 8f, label.sizeDelta.y);
            at.sizeDelta = new Vector2(width, at.sizeDelta.y);
        }

        /// <summary>It is what this screen is for at this moment, which may change with what has been done on it.</summary>
        public bool Leads
        {
            get => _leads;
            set
            {
                if (value == _leads) return;
                _leads = value;
                _mark.enabled = true;
                _mark.color = value ? HostLook.Ink : HostLook.Accent;
                Dress(currentSelectionState);
            }
        }

        /// <summary>What is typed, and the keys that a line or a list has uses of its own for. `typed` is null where there was nothing.</summary>
        public virtual void Keys(string typed, Keyboard keys, float now) { }

        /// <summary>Esc: takes away what was typed. False if there is nothing of the kind, and it means what it means everywhere.</summary>
        public virtual bool Clear() => false;

        /// <summary>Puts more under what it says, and answers how high that makes it.</summary>
        public float Explain(string note)
        {
            RectTransform at = (RectTransform)transform, label = Label.rectTransform;
            float x = label.anchoredPosition.x;
            if (Note == null) Note = HostLook.Write(at, "Note", x, 0f, at.sizeDelta.x - x - 24f, 0f, 14.5f, HostLook.Dim);
            Note.text = note;
            Note.color = _leads ? HostLook.Ink : HostLook.Dim;
            float high = HostLook.Needs(Note), top = 14f;
            HostLook.Move(label, x, top, label.sizeDelta.x, label.sizeDelta.y);
            HostLook.Move(_mark.rectTransform, _mark.rectTransform.anchoredPosition.x, top, _mark.rectTransform.sizeDelta.x, _mark.rectTransform.sizeDelta.y);
            HostLook.Move(Note.rectTransform, x, top + label.sizeDelta.y + 4f, Note.rectTransform.sizeDelta.x, high);
            float all = top + label.sizeDelta.y + 4f + high + 16f;
            at.sizeDelta = new Vector2(at.sizeDelta.x, all);
            return all;
        }

        protected override void DoStateTransition(SelectionState state, bool instant) { if (Label != null) Dress(state); }      // (it is asked before there is anything to dress)

        protected virtual void Dress(SelectionState state)
        {
            bool marked = state == SelectionState.Selected || state == SelectionState.Pressed && UnityEngine.EventSystems.EventSystem.current != null && UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject == gameObject;
            bool over = state == SelectionState.Highlighted;
            _ring.gameObject.SetActive(marked);
            if (Note != null) Note.color = _leads ? HostLook.Ink : HostLook.Dim;
            if (_leads)
            {
                _box.Set(state == SelectionState.Pressed ? Pal.Hex("#D8703A") : over || marked ? Pal.Hex("#FF9D68") : HostLook.Accent, Color.clear, 0f, 7f);
                Label.color = HostLook.Ink;
                return;
            }
            _box.Set(state == SelectionState.Pressed ? HostLook.Edge : over || marked ? HostLook.Raised : HostLook.Panel, HostLook.Edge, 1.25f, 7f);
            _mark.enabled = marked;
            Label.color = marked || over ? HostLook.Bright : HostLook.Text;
        }
    }
}
