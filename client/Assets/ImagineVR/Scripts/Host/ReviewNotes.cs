using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The first thing that a session shows (#324; docs/desktop-service.md, "Session notes"): at most five notes of what went wrong in it, for whoever mends
    /// ImagineVR. A note leads to its place in the timeline, and all of them are copied as one page. An AI is only asked with the switch on, which is here
    /// as well as in the settings, with what it may cost beside it.
    /// </summary>
    public sealed partial class ReviewSheet
    {
        const float Often = 1.5f, Side = 420f, Broad = 684f, Room = 360f, Row = 388f;
        const int Titled = 44;

        HostButton _viewNotes, _make, _copy, _toPlace, _byAi;
        HostList _notes;
        Notice _stand;
        TextMeshProUGUI _title, _where, _what, _likely, _after;

        Dictionary<string, object> _made;       // what was last said of the notes of the session that is chosen
        IReadOnlyList<Dictionary<string, object>> _noteRows = Array.Empty<Dictionary<string, object>>();
        string _lost, _refused, _copied;         // `_lost`: they couldn't be read, `_refused`: what was pressed wasn't done
        bool _asking, _making;
        float _nextLook, _now;

        void MakeNotesView()
        {
            _viewNotes = Button("Notes", 174f, () => { _view = View.Notes; Again(); }, 40f);
            _stand = new Notice(At, "Notes state");
            _notes = Made(HostList.Make(At, "Session notes", Side, Top + 28f, Broad, 5f * HostList.High + 4f, 14.5f, ToPlace));
            _notes.Fill = FillNote;
            _notes.Moved = () => { _copied = null; Again(); };
            _title = Text("Note title", 15.5f, HostLook.Bright);
            _where = Text("Note where", 14f, HostLook.Dim);
            _what = Text("Note what", 14.5f, HostLook.Text);
            _likely = Text("Note likely", 14.5f, HostLook.Text);
            _after = Text("Note next", 14.5f, HostLook.Text);
            _make = Button("Make notes", 180f, MakeNotes, 42f);
            _copy = Button("Copy for an agent", 242f, () =>
            {
                Host.Copy(_made.Text("page") ?? "");
                _copied = "Copied. Paste it to whoever mends ImagineVR.";
            }, 42f);
            _toPlace = Button("In the timeline", 222f, ToPlace, 42f);
            _byAi = Button("Notes by AI", 360f, () => Service.SwitchNotes(answer => { _refused = answer.Good ? null : Refused(answer, "notes"); Again(); }));
        }

        /// <summary>That one is marked. (A picture asks for it.)</summary>
        public void Marks(int note) { _notes.Set(_noteRows.Count, note); Again(); }

        void ForgetNotes()
        {
            _made = null;
            _noteRows = Array.Empty<Dictionary<string, object>>();
            _lost = _refused = _copied = null;
            _notes.Set(0, 0);
        }

        void ReadNotes()
        {
            if (_selectedId == null || !Service.Runs || _asking) return;
            _asking = true;
            int visit = _visit;
            string sid = _selectedId;
            Service.ReadNotes(sid, answer =>
            {
                if (_visit != visit) return;
                _asking = false;
                if (_selectedId != sid) ReadNotes();
                else if (!_making) Heard(answer);        // (else it is older than what was pressed since)
            });
        }

        void MakeNotes()
        {
            if (_making || _selectedId == null || !Service.Runs) return;
            _making = true;
            _refused = _copied = null;
            int visit = _visit;
            string sid = _selectedId;
            Service.MakeNotes(sid, answer =>
            {
                _making = false;
                if (_visit != visit || _selectedId != sid) return;
                if (answer.Good) Heard(answer);
                else _refused = answer.Message;
                Again();
            });
        }

        void Heard(ServiceAnswer answer)
        {
            string lost = answer.Good ? null : answer.Message;
            bool news = lost != _lost || answer.Good && answer.Said.Text("state") != _made.Text("state");
            _lost = lost;
            if (answer.Good) _made = answer.Said;
            if (!news) return;
            _noteRows = _made.Each("notes").ToArray();
            _notes.Set(_noteRows.Count, _notes.At);
            Again();
        }

        /// <summary>They are made some seconds after a session, and somebody may be waiting here for that.</summary>
        protected override void Move(float now)
        {
            _now = now;
            if (_view != View.Notes || _made == null || _made.Text("state") == "made" || now < _nextLook) return;
            _nextLook = now + Often;
            ReadNotes();
        }

        void ToPlace()
        {
            Dictionary<string, object> note = Note;
            string first = Named(note).FirstOrDefault();
            if (first == null) return;
            _named = Named(note);
            _show = "";
            _view = View.Timeline;
            LoadEvents(null, true, first);
        }

        Dictionary<string, object> Note => _notes.At < _noteRows.Count ? _noteRows[_notes.At] : null;
        static string[] Named(Dictionary<string, object> note) => note.Get("evidence") is List<object> all ? all.OfType<string>().ToArray() : new string[0];

        void FillNote(int index, HostList.Row row)
        {
            Dictionary<string, object> note = _noteRows[index];
            string weight = note.Text("weight");
            row.Mark.text = weight == "stopped" ? "✗" : weight == "hurts" ? "!" : "·";
            row.Mark.color = weight == "stopped" ? HostLook.Red : weight == "hurts" ? HostLook.Yellow : HostLook.Dim;
            row.Name.text = Terminal.Plain(HostWords.Cut(note.Text("title") ?? "", Titled));
            row.Side.text = Weighs(weight) + (note.Number("of") > 1.0 ? $" · {note.Number("seen"):0} of {note.Number("of"):0}" : "");
        }

        void HideNotes()
        {
            _stand.Put(Told.Kind.Absent, null, 0f, 0f, 0f);
            foreach (TextMeshProUGUI each in new[] { _title, _where, _what, _likely, _after }) each.gameObject.SetActive(false);
        }

        void LayNotes(float y)
        {
            HideNotes();
            Dictionary<string, object> chosen = _sessionRows.FirstOrDefault(each => each.Text("session_id") == _selectedId);
            string state = _made.Text("state"), why = _made.Text("why");
            bool made = state == "made", on = Service.NotesByAi == true;
            _rightHead.text = _copied ?? (made ? Heading(_made) : "Notes");

            float at = y + 26f, end = at + Room;
            (Told.Kind kind, string words) = (_refused ?? _lost) is string wrong ? (Told.Kind.Wrong, wrong) : _selectedId == null ? (Told.Kind.Waiting, "What went wrong in a session is written down here after it.") :
                state == null ? (Told.Kind.Waiting, "Asking for the notes.") : state == "making" || _making ? (Told.Kind.Busy, "The notes are being made.") :
                !made ? chosen.Yes("now") ? (Told.Kind.Waiting, "This session is going on. Its notes are made when it is over.") : (Told.Kind.Waiting, "There are no notes of this session.") :
                _noteRows.Count == 0 ? (Told.Kind.Good, "Nothing went wrong and nothing was marked. Nobody was asked.") : why != null ? (why == "off" ? Told.Kind.Waiting : Told.Kind.Setup, Without(why)) :
                _made.Yes("words") ? (Told.Kind.Waiting, "Some of the player's words went along: they had research recording on.") : (Told.Kind.Absent, null);
            at = _stand.Put(kind, words, Side, at, Broad, 10f);

            bool can = _selectedId != null && state != null && state != "making" && !_making && !chosen.Yes("now");
            if (made && _noteRows.Count > 0)
            {
                // as many of them as leave room for all of the one that is marked
                _letters = int.MaxValue;
                float needs = Details(Note, 0f), all = _noteRows.Count * HostList.High + 4f, one = HostList.High + 12f;
                // (as long as they may be, and with something to tell above them, there is too much of it: the page that is copied has all)
                for (int letters = 280; needs > end - at - one && letters > 100; letters -= 20) { _letters = letters; needs = Details(Note, 0f); }
                float tall = Mathf.Clamp(Mathf.Floor((end - at - needs - 12f) / HostList.High) * HostList.High + 4f, HostList.High + 4f, all);
                _notes.Tall(tall);
                Put(_notes, Side, at);
                Details(Note, at + tall + 8f);
                if (Named(Note).Length > 0) Put(_toPlace, Side, y + Row, true);
                Put(_copy, Side + 234f, y + Row);
            }
            else if (can && !made)
            {
                at = Say(_where, !on ? "Without an AI they are what ImagineVR counted itself, in plain words." : "Making them asks the AI once. " + Service.NotesCost, Side, at, Broad, 12f);
                _make.Label.text = "Make notes";
                Put(_make, Side, at, true);
            }
            if (can && made && _noteRows.Count > 0)
            {
                _make.Label.text = "Make again";
                Put(_make, Side + 488f, y + Row);
            }
            if (Service.NotesByAi != null)
            {
                _byAi.Label.text = Switch(on);
                _byAi.Explain(Service.NotesCost);
                Put(_byAi, Pad, y + 290f);
            }
        }

        /// <summary>The switch says by a cross and by a word whether it is on, as those of the settings do.</summary>
        public static string Switch(bool on) => (on ? "[x] " : "[ ] ") + "Notes by AI" + Terminal.Tag(on ? Terminal.Green : Terminal.Dim, on ? "  on" : "  off");

        int _letters;
        string Fits(string text) => text == null ? null : HostWords.Cut(text, _letters);

        /// <summary>All there is to one of them, from `y` on, and where that ends. What it is called and how bad it is stand in the list, if they fit there.</summary>
        float Details(Dictionary<string, object> note, float y)
        {
            string title = note.Text("title") ?? "";
            y = Say(_title, title.Length > Titled ? title : null, Side, y, Broad, 2f);
            double of = note.Number("of") ?? 0.0;
            y = Say(_where, note.Text("area") + (of > 1.0 ? $" · {note.Number("seen"):0} of the last {of:0} sessions" : "") + " · " + When(note), Side, y, Broad, 5f);
            y = Say(_what, Fits(note.Text("what") ?? note.Text("measured")), Side, y, Broad, 4f);
            y = Say(_likely, note.Text("likely") is string guess ? "Likely (a guess): " + Fits(guess) : null, Side, y, Broad, 4f);
            return Say(_after, note.Text("next") is string next ? "Look at next: " + Fits(next) : null, Side, y, Broad, 0f);
        }

        /// <summary>As whoever played remembers it: how often, and how far into the session.</summary>
        public static string When(Dictionary<string, object> note)
        {
            double times = note.Number("times") ?? 1.0;
            string often = times <= 1.0 ? "once" : HostWords.Count(times) + " times";
            if (!(note.Number("first_ms") is double first)) return often;
            string from = HostWords.Into(first), to = HostWords.Into(note.Number("last_ms") ?? first);
            if (times <= 1.0 || from == to) return often + ", at " + from;
            return often + ", " + from + " to " + to + (note.Number("every_ms") is double every ? ", every " + HostWords.Into(every) : "");
        }

        static string Weighs(string weight) => weight == "stopped" ? "stopped play" : weight == "hurts" ? "hurt play" : "odd";

        static string Heading(Dictionary<string, object> made)
        {
            string by = made.Text("by"), model = made.Text("model"), who = by == "claude" ? " by Claude" : by == "openrouter" ? " by " + HostWords.Cut(HostWords.Tail(model ?? "an AI"), 30) : "";
            double cost = made.Number("cost") ?? 0.0, liked = made.Number("liked") ?? 0.0;
            return Terminal.Plain("Notes" + who + (cost > 0.0 ? ", " + HostWords.Dollars(cost) : "") + (liked > 0.0 ? $" · {liked:0} moment{(liked == 1.0 ? "" : "s")} liked" : ""));
        }

        /// <summary>Why these are what was counted, and nobody put them into words.</summary>
        public static string Without(string why)
        {
            switch (why)
            {
                case "off": return "No AI was asked: notes by AI are switched off.";
                case "no_key": return "No AI was asked: there is no key for OpenRouter.";
                case "limit": return "No AI was asked: the spending limit is reached.";
                case "price_unknown": return "No AI was asked: with a spending limit, its price has to be known.";
                case "claude_not_listening": return "No AI was asked: Claude wasn't waiting.";
                case "wish_first": return "Claude had to stop writing them: a wish goes first.";
                case "failed": return "The AI couldn't be reached. These are what ImagineVR counted.";
                case "bad_answer": return "What the AI wrote couldn't be used. These are what ImagineVR counted.";
                default: return "No AI wrote these. They are what ImagineVR counted.";
            }
        }
    }
}
