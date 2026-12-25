using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>Redacted-by-default diagnostic archive preview, atomic creation and deletion (#309).</summary>
    public sealed class ExportSheet : HostSheet
    {
        readonly TextMeshProUGUI _status, _previewText, _createdText;
        readonly HostButton _includeResearch, _includeNotes, _refresh, _create, _delete, _back;
        readonly HostList _sessions;

        IReadOnlyList<Dictionary<string, object>> _sessionRows = Array.Empty<Dictionary<string, object>>();
        Dictionary<string, object> _preview;
        string _selectedId, _createdFile, _createdSummary, _error;
        bool _researchOn, _notesOn, _busy, _confirmDelete;
        int _visit;

        public ExportSheet(HostScreens host) : base(host, HostPage.Export, "Export diagnostics")
        {
            _status = Text("Export status", 15.5f, HostLook.Dim);
            _previewText = Text("Export preview", 14.5f, HostLook.Text);
            _createdText = Text("Export result", 14.5f, HostLook.Green);

            _sessions = Made(HostList.Make(At, "Export sessions", 712f, Top + 28f, 392f, 240f, 14f, PickSession));
            _sessions.Fill = FillSession;
            _sessions.Moved = PickSession;
            HostLook.Write(At, "Export session head", 712f, Top, 392f, 24f, 15.5f, HostLook.Bright, "Choose session");

            _includeResearch = Button("Research text: Off", 312f, () => { _researchOn = !_researchOn; LoadPreview(); }, 42f);
            _includeNotes = Button("Feedback notes: Off", 312f, () => { _notesOn = !_notesOn; LoadPreview(); }, 42f);
            _refresh = Button("Refresh preview", 216f, LoadPreview, 44f);
            _create = Button("Create export", 200f, Create, 44f);
            _delete = Button("Delete export", 210f, Delete, 44f);
            _back = Button("Back", 140f, Back, 44f);
        }

        public override void Opened()
        {
            base.Opened();
            _researchOn = _notesOn = _confirmDelete = false;
            _error = _createdFile = _createdSummary = null;
            _preview = null;
            LoadSessions();
        }

        public override void Closed()
        {
            _visit++;
            _busy = _confirmDelete = false;
        }

        void Back()
        {
            if (_confirmDelete) { _confirmDelete = false; return; }
            Host.Back();
        }

        void LoadSessions()
        {
            if (!Service.Runs) { _error = NotUp; Again(); return; }
            int visit = _visit;
            Service.ReadReviews(answer =>
            {
                if (_visit != visit) return;
                if (!answer.Good) { _error = answer.Message; Again(); return; }
                _sessionRows = answer.Said.Each("sessions").ToArray();
                int idx = 0;
                for (int i = 0; i < _sessionRows.Count; i++)
                    if (_sessionRows[i].Yes("now")) { idx = i; break; }
                _sessions.Set(_sessionRows.Count, idx);
                _selectedId = _sessionRows.Count > 0 ? _sessionRows[idx].Text("session_id") : null;
                LoadPreview();
            });
        }

        void PickSession()
        {
            if (_sessions.At < 0 || _sessions.At >= _sessionRows.Count) return;
            string id = _sessionRows[_sessions.At].Text("session_id");
            if (id == null || id == _selectedId) return;
            _selectedId = id;
            _confirmDelete = false;
            LoadPreview();
        }

        void LoadPreview()
        {
            if (!Service.Runs) { _error = NotUp; Again(); return; }
            _busy = true;
            _error = null;
            int visit = _visit;
            Service.PreviewExport(_selectedId, _researchOn, _notesOn, answer =>
            {
                if (_visit != visit) return;
                _busy = false;
                if (answer.Good) _preview = answer.Said;
                else { _preview = null; _error = answer.Message; }
                Again();
            });
        }

        void Create()
        {
            if (_busy || !Service.Runs) return;
            _busy = true;
            _error = _createdSummary = null;
            _confirmDelete = false;
            int visit = _visit;
            Service.CreateExport(_selectedId, _researchOn, _notesOn, answer =>
            {
                if (_visit != visit) return;
                _busy = false;
                if (answer.Good)
                {
                    _createdFile = answer.Said.Text("filename");
                    string sha = answer.Said.Text("sha256") ?? "";
                    if (sha.Length > 12) sha = sha.Substring(0, 12);
                    double bytes = answer.Said.Number("bytes") ?? 0;
                    _createdSummary = $"Created {_createdFile} ({bytes:0} B, sha256 {sha}…)\nSaved in: {answer.Said.Text("path")}";
                }
                else _error = answer.Code == "no_space" ? "Not enough free disk space on this Mac for the diagnostic export." : answer.Message;
                Again();
            });
        }

        void Delete()
        {
            if (_createdFile == null || _busy || !Service.Runs) return;
            if (!_confirmDelete) { _confirmDelete = true; return; }
            _confirmDelete = false;
            _busy = true;
            _error = null;
            int visit = _visit;
            Service.DeleteExport(_createdFile, answer =>
            {
                if (_visit != visit) return;
                _busy = false;
                if (answer.Good && answer.Said.Yes("ok")) { _createdSummary = "Export deleted."; _createdFile = null; }
                else _error = answer.Good ? "Could not delete that export file." : answer.Message;
                Again();
            });
        }

        void FillSession(int index, HostList.Row row)
        {
            Dictionary<string, object> s = _sessionRows[index];
            string id = s.Text("session_id") ?? "?";
            bool now = s.Yes("now");
            row.Mark.text = now ? "●" : "○";
            row.Mark.color = now ? HostLook.Green : HostLook.Dim;
            row.Name.text = (id.Length > 8 ? id.Substring(0, 8) : id) + (now ? " (live)" : "");
            row.Side.text = s.Number("markers") is double m && m > 0 ? $"{m:0} marker{(m == 1 ? "" : "s")}" : "";
        }

        protected override float Lay(float y)
        {
            _includeResearch.Label.text = "Research text: " + (_researchOn ? "On" : "Off");
            _includeNotes.Label.text = "Feedback notes: " + (_notesOn ? "On" : "Off");

            string head = _error ?? (_busy ? "Working…" : "Exports default to redacted diagnostics. Raw audio, saves, keys and pairing codes are never included.");
            y = Say(_status, head, Pad, y, Main, 10f);

            Put(_includeResearch, Pad, y, width: 312f);
            Put(_includeNotes, Pad + 324f, y, width: 316f);
            y += 52f;

            string preview;
            if (_preview == null || string.IsNullOrEmpty(_preview.Text("export_mode")))
                preview = "No preview available yet.";
            else
            {
                List<string> included = (_preview.Get("included_files") as List<object> ?? new List<object>()).OfType<string>().ToList();
                string includedText = string.Join(", ", included.Take(8)) + (included.Count > 8 ? $" (+{included.Count - 8} more)" : "");
                string researchNote = _researchOn && !_preview.Yes("research_available") ? " · no research recorded" : "";
                preview = $"Mode: {_preview.Text("export_mode")} · {(_preview.Yes("mac_only") ? "Mac-only (no headset trace)" : "Headset + Mac")}{researchNote} · about {HostWords.Megabytes(_preview.Number("estimated_bytes") ?? 0)}\n"
                    + "Included: " + includedText + "\n"
                    + "Excluded: " + string.Join(", ", (_preview.Get("excluded_categories") as List<object> ?? new List<object>()).OfType<string>());
            }
            y = SayLines(_previewText, preview, Pad, y, Main, 10f);
            y = SayLines(_createdText, _createdSummary, Pad, y, Main, 10f);

            Put(_create, Pad, y, true, width: 200f);
            Put(_refresh, Pad + 210f, y, width: 216f);
            if (_createdFile != null)
            {
                _delete.Label.text = _confirmDelete ? "Confirm delete" : "Delete export";
                Put(_delete, Pad + 436f, y, width: 204f);
            }
            y += High + 12f;

            Put(_sessions, 712f, Top + 28f);
            _back.Label.text = _confirmDelete ? "Cancel" : "Back";
            Put(_back, Pad, Mathf.Max(y, Top + 286f));
            return Mathf.Max(y, Top + 286f) + High;
        }
    }
}
