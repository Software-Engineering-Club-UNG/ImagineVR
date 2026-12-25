using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>What became of a session: its notes (ReviewNotes.cs), its figures, and what happened in it, line by line (#310, #324).</summary>
    public sealed partial class ReviewSheet : HostSheet
    {
        static readonly (string Label, string Key)[] Filters =
        {
            ("All", ""), ("Errors", "errors"), ("Slow", "slow"), ("Feedback", "feedback"), ("World", "world")
        };

        readonly TextMeshProUGUI _status, _detail, _rightHead;
        readonly HostList _sessions, _events;
        readonly HostButton _refresh, _viewOverview, _viewTimeline, _prevPage, _nextPage, _includeResearch, _includeNotes, _back;
        readonly HostButton[] _filterButtons = new HostButton[Filters.Length];

        IReadOnlyList<Dictionary<string, object>> _sessionRows = Array.Empty<Dictionary<string, object>>();
        Dictionary<string, object> _overview;
        IReadOnlyList<Dictionary<string, object>> _eventItems = Array.Empty<Dictionary<string, object>>();
        readonly Stack<string> _afterHistory = new Stack<string>();
        string _selectedId, _currentAfter, _nextCursor, _error, _show = "";
        int _totalEvents, _visit, _inFlight;
        bool _researchOn, _notesOn;
        View _view;
        string _place;                  // the item that was asked for, and whether it was there
        bool _gone;
        string[] _named = new string[0];        // what the note that led here goes by

        enum View { Notes, Overview, Timeline }

        public ReviewSheet(HostScreens host) : base(host, HostPage.Review, "Session review")
        {
            _status = Text("Review status", 15.5f, HostLook.Dim);
            _rightHead = HostLook.Write(At, "Review pane heading", 420f, Top, 684f, 24f, 15.5f, HostLook.Bright);
            _detail = HostLook.Write(At, "Review overview", 420f, Top + 28f, 684f, 344f, 14f, HostLook.Text);
            _detail.overflowMode = TextOverflowModes.Ellipsis;

            _sessions = Made(HostList.Make(At, "Sessions", Pad, Top + 52f, 360f, 136f, 14.5f, PickSession, 152f));
            _sessions.Fill = FillSession;
            _sessions.Moved = PickSession;

            _events = Made(HostList.Make(At, "Timeline", 420f, Top + 78f, 684f, 260f, 13.5f, () => { }));
            _events.Fill = FillEvent;

            _refresh = Button("Refresh", 174f, LoadSessions, 40f);
            _viewOverview = Button("Overview", 174f, () => { _view = View.Overview; Again(); }, 40f);
            _viewTimeline = Button("Timeline", 174f, () => { _view = View.Timeline; LoadEvents(null, true); }, 40f);
            MakeNotesView();
            _prevPage = Button("Prev page", 152f, PrevPage, 38f);
            _nextPage = Button("Next page", 152f, NextPage, 38f);
            _includeResearch = Button("Research words: Off", 360f, ToggleResearch, 38f);
            _includeNotes = Button("Feedback notes: Off", 360f, ToggleNotes, 38f);
            _back = Button("Back", 160f, Host.Back, 42f);

            for (int i = 0; i < Filters.Length; i++)
            {
                string key = Filters[i].Key;
                _filterButtons[i] = Button(Filters[i].Label, 96f, () =>
                {
                    _show = key;
                    _view = View.Timeline;
                    LoadEvents(null, true);
                }, 36f);
            }
        }

        public override void Opened()
        {
            base.Opened();
            _researchOn = _notesOn = false;
            _view = View.Notes;
            _show = "";
            _error = null;
            _overview = null;
            _eventItems = Array.Empty<Dictionary<string, object>>();
            _afterHistory.Clear();
            _currentAfter = _nextCursor = null;
            _totalEvents = 0;
            ForgetNotes();
            Service.ReadChoices();          // (whether an AI is asked, and for how much)
            LoadSessions();
        }

        public override void Closed()
        {
            _visit++;
            _inFlight = 0;
            _asking = false;
        }

        void ToggleResearch()
        {
            _researchOn = !_researchOn;
            if (_view == View.Timeline && _selectedId != null) LoadEvents(_currentAfter, false);
        }

        void ToggleNotes()
        {
            _notesOn = !_notesOn;
            if (_view == View.Timeline && _selectedId != null) LoadEvents(_currentAfter, false);
        }

        void LoadSessions()
        {
            if (!Service.Runs) { _error = NotUp; Again(); return; }
            _inFlight++;
            _error = null;
            int visit = _visit;
            Service.ReadReviews(answer =>
            {
                if (_visit != visit) return;
                _inFlight = Math.Max(0, _inFlight - 1);
                if (!answer.Good) { _error = answer.Message; _sessionRows = Array.Empty<Dictionary<string, object>>(); Again(); return; }
                _sessionRows = answer.Said.Each("sessions").ToArray();
                int idx = 0;
                if (_selectedId != null)
                {
                    for (int i = 0; i < _sessionRows.Count; i++)
                        if (_sessionRows[i].Text("session_id") == _selectedId) { idx = i; break; }
                }
                _sessions.Set(_sessionRows.Count, idx);
                if (_sessionRows.Count > 0)
                {
                    _selectedId = _sessionRows[idx].Text("session_id");
                    LoadSelected();
                }
                else
                {
                    _selectedId = null;
                    _overview = null;
                    _eventItems = Array.Empty<Dictionary<string, object>>();
                }
                Again();
            });
        }

        void PickSession()
        {
            if (_sessions.At < 0 || _sessions.At >= _sessionRows.Count) return;
            string id = _sessionRows[_sessions.At].Text("session_id");
            if (id == null || id == _selectedId) return;
            _selectedId = id;
            _afterHistory.Clear();
            _currentAfter = _nextCursor = null;
            LoadSelected();
        }

        void LoadSelected()
        {
            if (_selectedId == null || !Service.Runs) return;
            _overview = null;
            ForgetNotes();
            ReadNotes();
            _inFlight++;
            _error = null;
            int visit = _visit;
            string sid = _selectedId;
            Service.ReadReview(sid, answer =>
            {
                if (_visit != visit) return;
                _inFlight = Math.Max(0, _inFlight - 1);     // (whatever it was about, it is not being read any more)
                if (_selectedId != sid) { Again(); return; }
                if (answer.Good) _overview = answer.Said;
                else _error = answer.Message;
                Again();
            });
            if (_view == View.Timeline) LoadEvents(null, true);
        }

        /// <summary>A page of it: what comes after an item, or, with `at`, the place of one.</summary>
        void LoadEvents(string after, bool resetHistory, string at = null)
        {
            if (_selectedId == null || !Service.Runs) return;
            if (resetHistory) _afterHistory.Clear();
            _currentAfter = after;
            (_place, _gone) = (at, false);
            if (at == null && resetHistory) _named = new string[0];
            _inFlight++;
            _error = null;
            int visit = _visit;
            string sid = _selectedId;
            Service.ReadReviewEvents(sid, _show, after, _researchOn, _notesOn, answer =>
            {
                if (_visit != visit) return;
                _inFlight = Math.Max(0, _inFlight - 1);     // (whatever it was about, it is not being read any more)
                if (_selectedId != sid) { Again(); return; }
                if (!answer.Good) { _error = answer.Message; _eventItems = Array.Empty<Dictionary<string, object>>(); Again(); return; }
                _eventItems = answer.Said.Each("items").ToArray();
                _totalEvents = (int)(answer.Said.Number("total") ?? _eventItems.Count);
                _nextCursor = answer.Said.Text("next");
                int here = 0;
                if (at != null)
                {
                    here = Array.FindIndex(_eventItems.ToArray(), each => each.Text("id") == at);
                    _gone = here < 0;
                    if (here > 0) _afterHistory.Push("");       // there may be more before it
                }
                _events.Set(_eventItems.Count, Math.Max(0, here));
                Again();
            }, at);
        }

        void NextPage()
        {
            if (_nextCursor == null) return;
            _afterHistory.Push(_currentAfter ?? "");
            LoadEvents(_nextCursor, false);
        }

        void PrevPage()
        {
            if (_afterHistory.Count == 0) return;
            string prev = _afterHistory.Pop();
            LoadEvents(prev.Length == 0 ? null : prev, false);
        }

        void FillSession(int index, HostList.Row row) => Session(_sessionRows[index], row);

        /// <summary>One session in a list, wherever there is one: when it was, how long, and how often somebody marked something.</summary>
        internal static void Session(Dictionary<string, object> s, HostList.Row row)
        {
            bool now = s.Yes("now");
            row.Mark.text = now ? "●" : "○";
            row.Mark.color = now ? HostLook.Green : HostLook.Dim;
            row.Name.text = HostWords.When(s.Number("began_utc_ms"));
            double markers = s.Number("markers") ?? 0;
            row.Side.text = now ? "going on" : HostWords.Lasted(s.Number("ms")) + (markers > 0 ? $" · {markers:0} mark{(markers == 1 ? "" : "s")}" : "");
        }

        void FillEvent(int index, HostList.Row row)
        {
            Dictionary<string, object> item = _eventItems[index];
            string kind = item.Text("kind");
            row.Mark.text = kind == "feedback" ? "!" : item.Yes("error") ? "✗" : item.Yes("slow") ? "…" : "·";
            row.Mark.color = kind == "feedback" ? HostLook.Yellow : item.Yes("error") ? HostLook.Red : item.Yes("slow") ? HostLook.Blue : HostLook.Dim;
            string label = kind == "feedback"
                ? $"feedback {item.Text("category") ?? "other"} ({item.Text("source") ?? "?"})" + (item.Number("rating") is double r ? $" · {r:0}/5" : "")
                    + (_notesOn && item.Text("note") is string note ? " · " + HostWords.Cut(note, 28) : "")
                : $"{item.Text("role") ?? "?"} · {item.Text("event") ?? "?"}" + (item.Text("request") is string req ? " · " + req.Substring(0, Math.Min(6, req.Length)) : "");
            row.Name.text = Terminal.Plain(label);
            row.Name.color = Array.IndexOf(_named, item.Text("id")) >= 0 ? HostLook.Accent : HostLook.Text;
            row.Side.text = Moment(item.Get("ms"));
        }

        protected override float Lay(float y)
        {
            _includeResearch.Label.text = "Research words: " + (_researchOn ? "On" : "Off");
            _includeNotes.Label.text = "Feedback notes: " + (_notesOn ? "On" : "Off");
            string head = _error != null ? _error : _inFlight > 0 ? "Reading session files…" : _sessionRows.Count == 0 ? "No sessions on this Mac yet." : $"{_sessionRows.Count} session{(_sessionRows.Count == 1 ? "" : "s")} · read-only";
            Say(_status, head, Pad, y, 360f, 0f);
            Put(_sessions, Pad, y + 52f);

            foreach (var (button, name, view) in new[] { (_viewNotes, "Notes", View.Notes), (_viewOverview, "Overview", View.Overview), (_viewTimeline, "Timeline", View.Timeline) })
                button.Label.text = _view == view ? Terminal.Tag(Terminal.Accent, name + " ·") : name;
            Put(_viewNotes, Pad, y + 198f, width: 174f);
            Put(_viewOverview, Pad + 186f, y + 198f, width: 174f);
            Put(_viewTimeline, Pad, y + 244f, width: 174f);
            Put(_refresh, Pad + 186f, y + 244f, width: 174f);

            _rightHead.gameObject.SetActive(true);
            if (_view == View.Notes) LayNotes(y);
            else HideNotes();
            if (_view == View.Notes) _detail.gameObject.SetActive(false);
            else if (_view == View.Timeline)
            {
                Put(_includeResearch, Pad, y + 290f, width: 360f);
                Put(_includeNotes, Pad, y + 336f, width: 360f);
                _detail.gameObject.SetActive(false);
                _rightHead.text = _gone ? "That isn't in the timeline any more. This is how it begins." : $"Timeline · {_totalEvents} item{(_totalEvents == 1 ? "" : "s")}" + (_show.Length > 0 ? $" · {_show}" : "");
                float fx = 420f;
                for (int i = 0; i < _filterButtons.Length; i++)
                {
                    _filterButtons[i].Label.text = Filters[i].Label;
                    float wide = 56f + 10.8f * Filters[i].Label.Length;
                    Put(_filterButtons[i], fx, y + 30f, Filters[i].Key == _show, wide);
                    fx += wide + 8f;
                }
                Put(_events, 420f, y + 78f);
                if (_place != null && !_gone) First = _events;
                if (_afterHistory.Count > 0) Put(_prevPage, 786f, y + 344f);
                if (_nextCursor != null) Put(_nextPage, 952f, y + 344f);
            }
            else
            {
                _rightHead.text = _selectedId != null ? "Overview · " + _selectedId : "Overview";
                _detail.gameObject.SetActive(true);
                _detail.text = PlainLines(FormatOverview(_overview));
            }

            Put(_back, Pad, y + Row);
            return y + Row + 44f;
        }

        public static string FormatOverview(Dictionary<string, object> o)
        {
            if (o == null) return "Select a session to inspect its figures.";
            var sb = new StringBuilder();
            string dur = o.Number("ms") is double ms ? $"{Math.Round(ms / 1000.0):0} s" : "unavailable";
            Dictionary<string, object> src = o.Under("sources");
            sb.Append($"Duration: {dur} · Events: {o.Number("events") ?? 0:0} · Sources H:{src.Number("headset") ?? 0:0} W:{src.Number("host") ?? 0:0} S:{src.Number("service") ?? 0:0}\n");

            Dictionary<string, object> w = o.Under("wishes");
            Dictionary<string, object> outc = w.Under("outcomes");
            sb.Append($"Wishes: attempted {w.Number("attempted") ?? 0:0} · accepted {FmtCount(w.Under("accepted"))} · usable {FmtCount(w.Under("usable"))} · unverified {FmtCount(w.Under("unverified"))}\n");
            sb.Append($"Outcomes: done {outc.Number("done") ?? 0:0} · stopped {outc.Number("stopped") ?? 0:0} · failed {outc.Number("failed") ?? 0:0} · unknown {outc.Number("unknown") ?? 0:0}\n");

            Dictionary<string, object> g = o.Under("generation");
            sb.Append($"First token: {FmtMeasure(g.Under("asked_to_first_token_ms"))} · Placed: {FmtMeasure(g.Under("asked_to_placed_ms"))}\n");
            sb.Append($"Shown: {FmtMeasure(g.Under("asked_to_shown_ms"))} · Usable: {FmtMeasure(g.Under("asked_to_usable_ms"))}\n");

            Dictionary<string, object> act = o.Under("actions");
            Dictionary<string, object> refu = o.Under("refused_actions");
            Dictionary<string, object> sv = o.Under("saves");
            Dictionary<string, object> br = o.Under("breaks");
            sb.Append($"Actions: {FmtOpt(act.Number("total"))} (refused {FmtCount(refu)}) · Corrections after undo: {FmtCount(o.Under("corrections").Under("after_undo"))}\n");
            if (br.Number("never_came_back") is double never && never > 0.0) sb.Append("The headset went and did not come back.\n");
            if (br.Number("app_left_ms") is double left) sb.Append("The headset was put away at " + HostWords.Into(left) + ".\n");
            sb.Append($"Saves: {FmtOpt(sv.Number("durable"))} durable, {FmtOpt(sv.Number("failed"))} failed, {FmtOpt(sv.Number("unknown"))} unknown · Breaks: {FmtOpt(br.Number("n"))} ({br.Number("recovered") ?? 0:0} recovered)\n");

            Dictionary<string, object> c = o.Under("costs");
            sb.Append($"Costs: confirmed {FmtDollars(c.Number("confirmed"))} · calculated {FmtDollars(c.Number("calculated"))} · estimated {FmtDollars(c.Number("estimated"))} · unpriced {FmtOpt(c.Number("unpriced_requests"))} · beside {FmtOpt(c.Number("beside"))}\n");

            Dictionary<string, object> fb = o.Under("feedback");
            sb.Append($"Feedback: {fb.Number("markers") ?? 0:0} markers · {fb.Number("rated") ?? 0:0} wearer-rated · {fb.Number("notes") ?? 0:0} notes · {fb.Number("partial") ?? 0:0} partial\n");

            Dictionary<string, object> m = o.Under("missing");
            string missingSrc = m.Get("sources") is List<object> msList && msList.Count > 0 ? string.Join(",", msList.OfType<string>()) : "none";
            sb.Append($"Missing: sources={missingSrc} · unreadable={m.Number("unreadable_lines") ?? 0:0} · unread files={m.Number("unread_files") ?? 0:0}");
            return sb.ToString();
        }

        static string FmtOpt(double? v) => v.HasValue ? v.Value.ToString("0", CultureInfo.InvariantCulture) : "unavailable";
        static string FmtDollars(double? v) => v.HasValue ? HostWords.Dollars(v.Value) : "unavailable";

        static string FmtCount(Dictionary<string, object> c)
        {
            if (c == null) return "unavailable";
            string n = FmtOpt(c.Number("n"));
            double of = c.Number("of") ?? 0;
            double un = c.Number("unavailable") ?? 0;
            return un > 0 ? $"{n}/{of:0} ({un:0} unavail)" : $"{n}/{of:0}";
        }

        static string FmtMeasure(Dictionary<string, object> m)
        {
            if (m == null) return "unavailable";
            double n = m.Number("n") ?? 0, of = m.Number("of") ?? 0;
            if (n <= 0) return $"unavailable (0/{of:0})";
            return $"{FormatRange(m.Get("median_ms"))} ({n:0}/{of:0})";
        }

        /// <summary>When something was, by the clock of the session as the notes have it, and how unsure that is.</summary>
        static string Moment(object raw)
        {
            if (!(raw is List<object> list) || list.Count < 2 || !(list[0] is double from) || !(list[1] is double to)) return "—";
            string at = HostWords.Into(from) + "." + (Math.Floor(from) % 1000.0).ToString("000", CultureInfo.InvariantCulture);
            return to - from < 0.5 ? at : at + " +" + Math.Round(to - from).ToString("0", CultureInfo.InvariantCulture) + " ms";
        }

        static string FormatRange(object raw)
        {
            if (!(raw is List<object> list) || list.Count < 2 || list[0] == null || list[1] == null) return "—";
            double lo = Convert.ToDouble(list[0], CultureInfo.InvariantCulture);
            double hi = Convert.ToDouble(list[1], CultureInfo.InvariantCulture);
            return Math.Abs(hi - lo) < 0.5 ? $"{lo:0} ms" : $"{lo:0}-{hi:0} ms";
        }
    }
}
