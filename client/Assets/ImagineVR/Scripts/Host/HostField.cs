using System;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace ImagineVR
{
    /// <summary>
    /// A line to type in. While it has the focus a letter is a letter, and Space a space; Enter says that this is it, Tab and the arrows up
    /// and down lead on, and Esc takes away what was typed. One that is masked shows dots, as many as fit, and has no other way to show what
    /// is in it: it can't be copied from, and it is not in the text of anything on the screen.
    /// </summary>
    public sealed class HostField : HostButton
    {
        public const int Longest = 300;
        const float Wait = 0.45f, Again = 0.04f;

        /// <summary>What is on the clipboard. It is only read, and only when somebody pastes. (A test puts another here.)</summary>
        public static Func<string> Clipboard = () => GUIUtility.systemCopyBuffer;

        readonly StringBuilder _text = new StringBuilder();
        string _hint;
        bool _masked, _all;
        float _size, _repeat;
        Box _caret, _chosen;

        /// <summary>Something was typed, pasted or taken away.</summary>
        public Action Changed;

        /// <summary>What is in it, for whoever it is for.</summary>
        public string Text => _text.ToString();
        public bool Empty => _text.Length == 0;

        public static HostField Make(Transform parent, string name, float x, float y, float width, float height, float size, string hint, bool masked, Action entered)
        {
            HostField f = Make<HostField>(parent, name, x, y, width, height, size, entered, false, false);
            f._hint = hint;
            f._masked = masked;
            f._size = size;
            f.Label.richText = false;
            f.Label.textWrappingMode = TextWrappingModes.NoWrap;
            f._chosen = HostLook.Block(f.transform, "Chosen", 0f, 0f, 0f, size * 1.3f, HostLook.Of("#3D5A80", 1f), 2f);
            f._chosen.transform.SetSiblingIndex(f.Label.transform.GetSiblingIndex());
            f._caret = HostLook.Block(f.transform, "Caret", 0f, 0f, 2f, size * 1.2f, HostLook.Accent, 0f);
            f.Draw();
            return f;
        }

        public void Set(string text)
        {
            Wipe();
            _text.Append(text);
            Draw();
        }

        /// <summary>Nothing of it is left, here at least.</summary>
        void Wipe()
        {
            for (int i = 0; i < _text.Length; i++) _text[i] = '\0';
            _text.Clear();
            _all = false;
        }

        public override void Widen(float width)
        {
            base.Widen(width);
            Draw();
        }

        public override bool Clear()
        {
            if (Empty) return false;
            Wipe();
            Told();
            return true;
        }

        void Told()
        {
            Draw();
            Changed?.Invoke();
        }

        /// <summary>What somebody has copied elsewhere. A key goes in place of what was there; anything else is added.</summary>
        public void Paste()
        {
            string given = (Clipboard() ?? "").Trim().Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
            if (given == "") return;
            if (_masked) _all = true;
            Write(given);
        }

        void Write(string typed)
        {
            bool any = false;
            foreach (char c in typed)
            {
                if (char.IsControl(c) || c >= '\uE000' && c <= '\uF8FF') continue;       // (Enter and Tab come as letters too, and a Mac has letters of its own for the arrows)
                if (_all) Wipe();
                if (_text.Length >= Longest) break;
                _text.Append(c);
                any = true;
            }
            if (any) Told();
        }

        static bool Struck(Keyboard keys, string letter)
        {
            KeyControl key = keys.FindKeyOnCurrentKeyboardLayout(letter);       // where it is on this keyboard, which need not be an American one
            return key != null && key.wasPressedThisFrame;
        }

        public override void Keys(string typed, Keyboard keys, float now)
        {
            bool command = keys.leftCommandKey.isPressed || keys.rightCommandKey.isPressed;
            if (command)
            {
                if (Struck(keys, "v")) Paste();
                else if (Struck(keys, "a") && !Empty) { _all = true; Draw(); }
                else if (keys.backspaceKey.wasPressedThisFrame) Clear();
                return;
            }
            if (keys.backspaceKey.wasPressedThisFrame) _repeat = now + Wait;
            else if (!keys.backspaceKey.isPressed || now < _repeat)
            {
                if (typed != null) Write(typed);
                return;
            }
            else _repeat = now + Again;
            if (Empty) return;
            if (_all) Wipe();
            else _text.Length--;
            Told();
        }

        /// <summary>Enter, and Space too, come as this: one is a letter here.</summary>
        public override void OnSubmit(BaseEventData e)
        {
            if (Keyboard.current != null && Keyboard.current.spaceKey.isPressed) return;
            base.OnSubmit(e);
        }

        /// <summary>To the left and right there is nothing to go to from within a line.</summary>
        public override void OnMove(AxisEventData e)
        {
            if (e.moveDir == MoveDirection.Up || e.moveDir == MoveDirection.Down) base.OnMove(e);
        }

        /// <summary>A click is only to write in it.</summary>
        public override void OnPointerClick(PointerEventData e) { }

        void Draw()
        {
            if (_caret == null) return;
            RectTransform at = Label.rectTransform;
            float letter = _size * HostLook.Advance;
            int fit = Mathf.Max(1, (int)((((RectTransform)transform).sizeDelta.x - at.anchoredPosition.x - 16f) / letter));
            string shown = _masked ? new string('•', Mathf.Min(_text.Length, fit)) : _text.Length <= fit ? _text.ToString() : "…" + _text.ToString(_text.Length - fit + 1, fit - 1);
            Label.text = Empty ? _hint : shown;
            float x = at.anchoredPosition.x, top = -at.anchoredPosition.y;
            HostLook.Move(_chosen.rectTransform, x - 2f, top, shown.Length * letter + 4f, _size * 1.3f);
            HostLook.Move(_caret.rectTransform, x + (Empty ? -4f : shown.Length * letter + 1f), top + 1f, 2f, _size * 1.2f);
            _chosen.enabled = _all && !Empty;
            Dress(currentSelectionState);
        }

        protected override void Dress(SelectionState state)
        {
            base.Dress(state);
            if (_caret == null) return;
            if (Empty) Label.color = HostLook.Dim;
            _caret.enabled = Marked;
        }
    }
}
