using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Taking back the turns that changed the place, the last one first, and bringing them back again. Just before the
    /// first thing a turn changes, the place is noted as it is: its statements and all that has happened in it. Undo
    /// puts that up as a load would, notes what it takes down so that it can be redone, and tells the server. A turn that
    /// changes nothing leaves all of it as it was; one that does is where a new story begins, and what had been undone
    /// before it is gone. Nothing is read or written: no file, no save, no server and no model is needed.
    ///
    /// The headset has little memory, so there is a most to how many are kept (MostSteps) and to how much they come to
    /// (MostHeld), and the oldest go first. What is kept of a place is its words, as a file would have them, and no more.
    ///
    /// Taking the note must not be seen: the statements are shared with the ledger and what has happened is
    /// only collected. It is put into words on another thread.
    /// </summary>
    public sealed partial class Saves
    {
        /// <summary>The most statements a place may have and still be noted.</summary>
        public const int MaxNoted = Ledger.MaxEntries * 4;
        /// <summary>As many changes as can be gone through, back and forth, and as many bytes as all their places may come to: eight as big as a save can be.</summary>
        public const int MostSteps = 20, MostHeld = 4 * 1024 * 1024;

        /// <summary>A place as it was at one moment.</summary>
        sealed class Noted
        {
            public string Name;
            public Task<byte[]> Words;
            public Pose Left, Right;        // how each hand held what it did
            public int Bytes => Words.Status == TaskStatus.RanToCompletion ? Words.Result.Length : 0;
        }

        /// <summary>One turn that changed the place, and the place on the other side of it.</summary>
        struct Change
        {
            public Noted Place;
            public string Asked;
        }

        List<Change> _past = new List<Change>(), _next = new List<Change>();       // what can be undone, and redone; the nearest is the last
        (List<Change> Past, List<Change> Next, bool TooBig)? _aside;     // the same from before this turn, until it is known that the turn has changed something
        bool _marked, _loaded;      // this turn has changed something; and that was to load another place
        bool _tooBig, _older, _passed;      // why nothing is there: the place was too big to note, older ones have gone, what was undone was built over
        List<KeyValuePair<Prop, bool>> _inHand;     // while a place is put back: what was held in it, and whether in the right hand
        Pose _heldLeft, _heldRight;

        /// <summary>Whose hands what was held goes back to. Without them it waits within reach.</summary>
        public Rig Rig;
        /// <summary>What was asked for in the turn being played, once that is known.</summary>
        public string Asked;
        /// <summary>The place is as it was before some changes (true), or after them again. After the user has been told.</summary>
        public event Action<bool> Stepped;

        public bool CanUndo => _past.Count > 0;
        public bool CanRedo => _next.Count > 0;
        /// <summary>How many bytes of memory the places take up that can be gone back and forth to.</summary>
        public int BytesHeld { get { int sum = 0; foreach (Change c in _past) sum += c.Place.Bytes; foreach (Change c in _next) sum += c.Place.Bytes; return sum; } }
        /// <summary>Why there is nothing to undo, for the user.</summary>
        public string NoUndo => _tooBig ? "that cannot be undone: the place was too big to note first"
            : _older ? "there is nothing to undo any more: only the last " + MostSteps + " changes are kept, and fewer of a big place" : "there is nothing to undo";
        /// <summary>And to redo.</summary>
        public string NoRedo => "there is nothing to redo" + (_passed ? ": something has been changed since the last undo" : "");
        /// <summary>For the server, which is to know whether "redo that" can mean this: how many can be undone, and redone.</summary>
        public string History() => _past.Count + "," + _next.Count;

        /// <summary>A turn is about to be played.</summary>
        public void BeginTurn(string asked)
        {
            Asked = asked;
            Confirm();
            _marked = _loaded = false;
            _turning = true;
            if (!string.IsNullOrEmpty(asked)) Asking = null;     // that was the answer, and it was sent with it. What a story does by itself is none
        }

        /// <summary>The turn is about to change the place. The first time in a turn, how it is now is noted.</summary>
        public void Mark()
        {
            if (_marked && _changing) return;
            Task<Words> now = InWordsSoon();
            Hold(now);
            if (_marked) return;
            _marked = true;
            _aside = (_past, _next, _tooBig);
            Noted here = Note(now);
            _tooBig = here == null;
            _past = _tooBig ? new List<Change>() : new List<Change>(_past) { new Change { Place = here, Asked = Asked } };     // (what is too big to note leaves none: the one before it is not what undoing would mean)
            _next = new List<Change>();
        }

        /// <summary>Nothing came of anything the turn did to the place, so it is no change, and what could be undone and redone still can be.</summary>
        public void Unmark()
        {
            if (!_marked || _loaded || _aside == null) return;
            (_past, _next, _tooBig) = _aside.Value;
            _aside = null;
            _marked = false;
        }

        /// <summary>The turn is over, and what it did is a change: what had been undone before it cannot be redone any more.</summary>
        void Confirm()
        {
            if (_aside != null) _passed |= _aside.Value.Next.Count > 0;
            _aside = null;
        }

        /// <summary>The place as it is, or null when it is too big for that.</summary>
        Noted Note(Task<Words> now)
        {
            if (Ledger.Count > MaxNoted) return null;
            var here = new Noted { Name = Current, Words = now.ContinueWith(words => Utf8.GetBytes(string.Join("\n", words.Result.Lines) + "\n" + string.Join("\n", words.Result.State)), TaskScheduler.Default) };
            if (Rig == null) return here;
            if (Rig.LeftGrabber != null) here.Left = Rig.LeftGrabber.Hold;
            if (Rig.RightGrabber != null) here.Right = Rig.RightGrabber.Hold;
            return here;
        }

        /// <summary>Lets the oldest go, once the turn is over, while there are more than are kept: of what can be undone first, then of what was undone longest ago.</summary>
        void LetGo()
        {
            if (_turning || Loading) return;
            int held = BytesHeld;
            while (_past.Count + _next.Count > MostSteps || held > MostHeld)
            {
                List<Change> from = _past.Count > 0 ? _past : _next;
                held -= from[0].Place.Bytes;
                _tooBig |= _past.Count == 1 && from[0].Place.Bytes > MostHeld;
                _older |= from == _past;
                from.RemoveAt(0);
            }
        }

        /// <summary>There is no going back from here: everything was started over.</summary>
        public void ForgetUndo()
        {
            _past.Clear();
            _next.Clear();
            _aside = null;
            _tooBig = _older = _passed = false;
        }

        /// <summary>Takes back the last turns that changed the place. True when that was begun; the caller has stopped what was in hand.</summary>
        public bool Undo(int steps = 1) => Go(_past, _next, steps);

        /// <summary>Brings back what was undone last, or more of it. True when that was begun.</summary>
        public bool Redo(int steps = 1) => Go(_next, _past, steps);

        bool Go(List<Change> from, List<Change> to, int steps)
        {
            if (Loading || from.Count == 0) return false;
            Loading = true;
            _loading = StartCoroutine(PutBack(from, to, Mathf.Clamp(steps, 1, from.Count), Note(InWordsSoon())));
            return true;
        }

        IEnumerator PutBack(List<Change> from, List<Change> to, int steps, Noted here)
        {
            bool undo = from == _past;
            Change meant = from[from.Count - steps];
            // out of the words again, as if from a file: nothing in it is shared with what is taken down
            Task<List<Statement>> reading = meant.Place.Words.ContinueWith(words =>
            {
                var all = new List<Statement>();
                foreach (string line in Utf8.GetString(words.Result).Split('\n')) if (Statement.TryParse(line, out Statement s)) all.Add(s);
                return all;
            }, TaskScheduler.Default);
            while (!reading.IsCompleted) yield return null;
            if (reading.IsFaulted)
            {
                SessionLog.Write("saves", "what", undo ? "undo" : "redo", "error", reading.Exception.GetBaseException().Message);
                from.Remove(meant);      // it will not be read another time either, and the others may be
                Loading = false;
                _loading = null;
                _world.Note("that could not be " + (undo ? "undone" : "redone") + ": what was kept of the place could not be read. Everything here is as it was");
                yield break;
            }
            // each of them goes to the other side, with the place that is now on its other side
            Noted beyond = here;
            for (int i = 0; i < steps; i++)
            {
                Change change = from[from.Count - 1];
                from.RemoveAt(from.Count - 1);
                if (beyond != null) to.Add(new Change { Place = beyond, Asked = change.Asked });
                else to.Clear();        // what is here is too big to be come back to
                beyond = change.Place;
            }
            _marked = false;
            _aside = null;
            _passed = false;
            _inHand = new List<KeyValuePair<Prop, bool>>();
            _heldLeft = meant.Place.Left;
            _heldRight = meant.Place.Right;
            // the save it was called after may have been deleted since
            string name = meant.Place.Name;
            IEnumerator up = PutUp(reading.Result, name != null && Find(name, false, out _) != null ? name : null);
            while (up.MoveNext()) yield return up.Current;
            _inHand = null;
            var more = new List<string>();
            if (_past.Count > 0) more.Add(_past.Count + " more to undo");
            if (_next.Count > 0) more.Add(_next.Count + " to redo");
            _world.Note((undo ? "undone: " : "redone: ") + (steps > 1 ? steps + " changes, " + (undo ? "back to before " : "up to ") : "") + Told(meant.Asked) + (more.Count > 0 ? " (" + string.Join(", ", more) + ")" : ""));
            Stepped?.Invoke(undo);
        }

        /// <summary>What a turn was, to call it by.</summary>
        static string Told(string asked)
        {
            if (string.IsNullOrEmpty(asked)) return "what the story changed last";
            if (Preferences.Spoken(asked)) return "what you asked for last";
            return "\"" + (asked.Length > 60 ? asked.Substring(0, 57) + "..." : asked) + "\"";
        }

        /// <summary>A `history` statement: the user has said that they want something undone or redone. `steps` is how many, and all there are if it says more.</summary>
        public void Retrace(Statement s)
        {
            bool undo = s.Str("act") != "redo";
            int steps = Mathf.Max(1, s.Int("steps", 1)), there = (undo ? _past : _next).Count;
            if (there == 0) { _world.Note(undo ? NoUndo : NoRedo); return; }
            if (steps > there && steps < MostSteps) _world.Note("only " + there + (there == 1 ? " change" : " changes") + " can be " + (undo ? "undone" : "redone"));
            if (undo) Undo(steps); else Redo(steps);
        }

        /// <summary>What was in a hand that is still closed is in it again; the rest waits within reach.</summary>
        void HandBack()
        {
            if (_inHand == null || Rig == null) return;
            foreach (KeyValuePair<Prop, bool> held in _inHand)
            {
                Grabber hand = held.Value ? Rig.RightGrabber : Rig.LeftGrabber;
                if (hand != null) hand.TakeBack(held.Key, held.Value ? _heldRight : _heldLeft);
            }
        }
    }
}
