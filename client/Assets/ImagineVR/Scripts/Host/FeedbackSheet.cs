using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>Host-side feedback markers with optional note; never touches generation, prompts or saves (#308).</summary>
    public sealed class FeedbackSheet : HostSheet
    {
        static readonly (string Id, string Label)[] Categories =
        {
            ("bug", "Bug"), ("performance", "Performance"), ("incorrect_generation", "Wrong build"),
            ("voice_recognition", "Voice"), ("difficult_interaction", "Interaction"),
            ("confusing_instructions", "Instructions"), ("comfort", "Comfort"),
            ("idea", "Idea"), ("liked", "Liked"), ("other", "Other")
        };

        readonly TextMeshProUGUI _status, _listHead;
        readonly HostButton[] _catButtons = new HostButton[Categories.Length];
        readonly HostField _note;
        readonly HostButton _submit, _refresh, _back;
        readonly HostList _markers;

        IReadOnlyList<Dictionary<string, object>> _rows = Array.Empty<Dictionary<string, object>>();
        string _category = "bug", _pendingEventId, _message, _error;
        bool _busy;
        int _visit;

        public FeedbackSheet(HostScreens host) : base(host, HostPage.Feedback, "Feedback")
        {
            _status = Text("Feedback status", 15.5f, HostLook.Dim);
            _listHead = HostLook.Write(At, "Recent markers", 700f, Top, 404f, 24f, 15.5f, HostLook.Bright, "Session markers");

            for (int i = 0; i < Categories.Length; i++)
            {
                string id = Categories[i].Id;
                _catButtons[i] = Button(Categories[i].Label, 314f, () => { _category = id; _pendingEventId = null; }, 38f);
            }

            _note = Field("Note", "Optional note (never starts a turn)", false, Submit);
            _submit = Button("Save marker", 180f, Submit, 44f);
            _refresh = Button("Refresh", 136f, Load, 44f);
            _back = Button("Back", 140f, Host.Back, 44f);

            _markers = Made(HostList.Make(At, "Markers", 700f, Top + 30f, 404f, 294f, 14f, () => { }));
            _markers.Fill = FillMarker;
        }

        public override void Opened()
        {
            base.Opened();
            _error = _message = _pendingEventId = null;
            Load();
        }

        public override void Closed()
        {
            _visit++;
            _busy = false;
        }

        void Load()
        {
            if (!Service.Runs) { _error = NotUp; Again(); return; }
            int visit = _visit;
            Service.ListFeedback(null, answer =>
            {
                if (_visit != visit) return;
                if (answer.Good) _rows = answer.Said.Each("markers").ToArray();
                else _error = answer.Message;
                _markers.Set(_rows.Count, 0);
                Again();
            });
        }

        void Submit()
        {
            if (_busy || !Service.Runs) { if (!Service.Runs) _error = NotUp; return; }
            _busy = true;
            _error = _message = null;
            if (_pendingEventId == null) _pendingEventId = "host-" + Crypto.Hex(Crypto.Random(8));
            var payload = new Dictionary<string, object>
            {
                ["event_id"] = _pendingEventId,
                ["category"] = _category
            };
            string text = _note.Text.Trim();
            if (text.Length > 0) payload["note"] = text;
            int visit = _visit;
            Service.RecordFeedback(payload, answer =>
            {
                if (_visit != visit) return;
                _busy = false;
                if (answer.Good)
                {
                    _message = "Marker saved. No build or world change was triggered.";
                    _pendingEventId = null;
                    _note.Clear();
                    Load();
                }
                else _error = answer.Message;
                Again();
            });
        }

        void FillMarker(int index, HostList.Row row)
        {
            Dictionary<string, object> m = _rows[index];
            row.Mark.text = "!";
            row.Mark.color = HostLook.Yellow;
            row.Name.text = Terminal.Plain((m.Text("category") ?? "other").Replace('_', ' '));
            string src = m.Text("source") ?? "?";
            string rev = m.Number("revision") is double r ? $" · r{r:0}" : "";
            row.Side.text = src + rev;
        }

        protected override float Lay(float y)
        {
            string info = _error ?? _message ?? "Mark an issue or moment on the active session. This never runs the AI or alters the world.";
            y = Say(_status, info, Pad, y, Main, 14f);

            for (int i = 0; i < Categories.Length; i++)
            {
                int col = i % 2, row = i / 2;
                _catButtons[i].Label.text = (Categories[i].Id == _category ? "[x] " : "[ ] ") + Categories[i].Label;
                Put(_catButtons[i], Pad + col * 326f, y + row * 44f, Categories[i].Id == _category, 314f);
            }
            y += 228f;

            Put(_note, Pad, y, width: Main);
            y += High + 12f;

            Put(_submit, Pad, y, true, width: 184f);
            Put(_refresh, Pad + 196f, y, width: 136f);
            Put(_back, Pad + 344f, y, width: 140f);
            y += High;

            _listHead.gameObject.SetActive(true);
            Put(_markers, 700f, Top + 30f);

            return Mathf.Max(y, Top + 324f);
        }
    }
}
