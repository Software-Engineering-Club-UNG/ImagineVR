using System;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>At a desk: where a wish is typed, at the bottom of the window. Whether it has the keyboard says ImagineApp.Typing.</summary>
    public sealed class TypeBox : MonoBehaviour
    {
        const string FieldName = "ImaginePrompt";
        Rig _rig;
        Action<string> _send;
        string _typed = "";
        bool _focusField;

        public void Init(Rig rig, Action<string> send) { _rig = rig; _send = send; }

        void Update() { if (!_rig.XrActive && !ImagineApp.Typing && Controls.Type.Struck) _focusField = true; }

        void OnDisable() { ImagineApp.Typing = false; }

        void OnGUI()
        {
            if (_rig == null || _rig.XrActive || ImagineApp.Quiet) return;
            float w = Mathf.Min(Screen.width - 40f, 720f), h = 30f;
            var rect = new Rect((Screen.width - w) * 0.5f, Screen.height - h - 16f, w, h);

            Event e = Event.current;
            bool submit = false;
            if (ImagineApp.Typing && e.type == EventType.KeyDown)
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { submit = true; e.Use(); }
                else if (e.keyCode == KeyCode.Escape) { GUI.FocusControl(null); e.Use(); }
            }

            GUI.SetNextControlName(FieldName);
            GUI.skin.textField.fontSize = 16;
            _typed = GUI.TextField(rect, _typed, 300);
            if (_typed.Length == 0 && !ImagineApp.Typing)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.45f);
                GUI.Label(new Rect(rect.x + 8f, rect.y + 5f, rect.width, rect.height), "Press " + Controls.Type.Name(false) + " and type what you imagine...");
                GUI.color = Color.white;
            }
            if (_focusField) { GUI.FocusControl(FieldName); _focusField = false; }
            ImagineApp.Typing = GUI.GetNameOfFocusedControl() == FieldName;

            if (submit)
            {
                string text = _typed.Trim();
                _typed = "";
                GUI.FocusControl(null);
                ImagineApp.Typing = false;
                if (text.Length > 0) _send(text);
            }
        }
    }
}
