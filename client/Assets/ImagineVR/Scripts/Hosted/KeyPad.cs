using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Letters to choose from on the headset's panel, for who can't or won't speak (#188): with the stick and a button, or by pointing at them
    /// and pulling the trigger. It knows nothing of who gets what is written, and keeps it until it is told that it went.
    /// </summary>
    public sealed class KeyPad
    {
        /// <summary>As much as one wish may have: docs/hosted-play.md.</summary>
        public const int Longest = 600;
        const float Left = 48f, Top = 262f, Pitch = 80.4f, RowHigh = 76f, Gap = 6f;
        /// <summary>So many letters of what is written are shown, its end if it is longer: two lines, beneath the one that says who gets it.</summary>
        const int OnShow = 72;
        const float RepeatAfter = 0.45f, RepeatEach = 0.11f;

        public enum Act { None, Wrote, Send }

        sealed class Key
        {
            public string Label, Writes;
            public int Row;
            public Rect At;
            public Box Box;
            public TextMeshProUGUI Name;
            public float Middle => At.center.x;
        }

        static readonly string[] Letters = { "1234567890", "qwertyuiop", "asdfghjkl'", "zxcvbnm,.?" };

        readonly List<Key> _keys = new List<Key>();
        readonly StringBuilder _text = new StringBuilder();
        readonly RectTransform _all;
        Key _on, _pointed;
        float _repeatAt;
        bool _held;

        public KeyPad(Transform panel)
        {
            _all = HostLook.Place(panel, "Letters", 0f, 0f, 900f, 720f);
            for (int row = 0; row < Letters.Length; row++)
                for (int i = 0; i < Letters[row].Length; i++) Add(Letters[row][i].ToString(), Letters[row][i].ToString(), row, i, 1);
            Add("Space", " ", Letters.Length, 0, 4);
            Add("Delete", null, Letters.Length, 4, 3);
            Add("Send", null, Letters.Length, 7, 3);
            Choose(_keys.Find(key => key.Label == "g"));
            Show(false);
        }

        void Add(string label, string writes, int row, int column, int wide)
        {
            var at = new Rect(Left + column * Pitch, Top + row * RowHigh, wide * Pitch - Gap, RowHigh - Gap);
            var key = new Key { Label = label, Writes = writes, Row = row, At = at, Box = HostLook.Block(_all, "Key " + label, at.x, at.y, at.width, at.height, HostLook.Raised) };
            key.Name = HostLook.Write(_all, "Letter " + label, at.x, at.y, at.width, at.height, 32f, HostLook.Bright, label, TextAlignmentOptions.Center);
            _keys.Add(key);
        }

        public string Text => _text.ToString();
        public bool Blank => string.IsNullOrWhiteSpace(Text);
        /// <summary>What the next press does: the name of the key that is lit.</summary>
        public string On => _on.Label;
        public bool Shown => _all.gameObject.activeSelf;

        public void Show(bool shown) { if (Shown != shown) _all.gameObject.SetActive(shown); }

        /// <summary>It went: the next begins with nothing.</summary>
        public void Clear() => _text.Clear();

        /// <summary>What is written, with the place where the next letter goes.</summary>
        public string Draft => (_text.Length > OnShow ? "…" + _text.ToString(_text.Length - OnShow, OnShow) : Text) + "_";

        /// <summary>The stick, each frame: a step when it is pushed, and one after another while it is kept there.</summary>
        public void Steer(Vector2 stick, float now)
        {
            if (stick.sqrMagnitude < (_held ? 0.15f : 0.3f)) { _held = false; return; }
            if (_held && now < _repeatAt) return;
            _repeatAt = now + (_held ? RepeatEach : RepeatAfter);
            _held = true;
            _pointed = null;
            if (Mathf.Abs(stick.x) > Mathf.Abs(stick.y)) Beside(stick.x > 0f ? 1 : -1);
            else Over(stick.y > 0f ? -1 : 1);
        }

        void Beside(int step)
        {
            List<Key> row = _keys.FindAll(key => key.Row == _on.Row);
            Choose(row[(row.IndexOf(_on) + step + row.Count) % row.Count]);
        }

        void Over(int step)
        {
            int rows = Letters.Length + 1, to = (_on.Row + step + rows) % rows;
            Key nearest = null;
            foreach (Key key in _keys)
                if (key.Row == to && (nearest == null || Mathf.Abs(key.Middle - _on.Middle) < Mathf.Abs(nearest.Middle - _on.Middle))) nearest = key;
            Choose(nearest);
        }

        /// <summary>Where on the panel a hand points, from its top left corner, or null if it points past it. True while that is a key. A hand that rests on one doesn't hold the stick back.</summary>
        public bool Point(Vector2? at)
        {
            Key under = at is Vector2 place ? _keys.Find(key => key.At.Contains(place)) : null;
            if (under != null && under != _pointed) Choose(under);
            _pointed = under;
            return under != null && under == _on;
        }

        void Choose(Key key)
        {
            if (_on != null) Paint(_on, false);
            Paint(_on = key, true);
        }

        static void Paint(Key key, bool lit)
        {
            key.Box.Set(lit ? HostLook.Accent : HostLook.Raised, Color.clear, 0f, 6f);
            key.Name.color = lit ? HostLook.Ink : HostLook.Bright;
        }

        /// <summary>The key that is lit is pressed. To send is for whoever asked; with nothing written there is nothing to send.</summary>
        public Act Press()
        {
            if (_on.Label == "Send") return Blank ? Act.None : Act.Send;
            if (_on.Writes == null)
            {
                if (_text.Length == 0) return Act.None;
                _text.Length--;
                return Act.Wrote;
            }
            if (_text.Length >= Longest) return Act.None;
            _text.Append(_on.Writes);
            return Act.Wrote;
        }
    }
}
