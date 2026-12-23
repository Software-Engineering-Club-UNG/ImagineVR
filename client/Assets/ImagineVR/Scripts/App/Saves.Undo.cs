using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Taking back the last turn that changed the place. Just before the first thing a turn changes, the
    /// place is noted as it is: its statements and all that has happened in it, one place and no more. Undo
    /// puts that up as a load would, and tells the server so. A turn that changes nothing leaves the note
    /// there was. Nothing is read or written: no file, no save, no server and no model is needed.
    ///
    /// Taking the note must not be seen: the statements are shared with the ledger and what has happened is
    /// only collected. It is put into words if it is ever wanted.
    /// </summary>
    public sealed partial class Saves
    {
        /// <summary>The most statements a place may have and still be noted.</summary>
        public const int MaxNoted = Ledger.MaxEntries * 4;

        sealed class Point
        {
            public string Name, Asked;
            public Ledger Ledger;
            public List<Dictionary<string, object>> State;
            public Pose Left, Right;        // how each hand held what it did
        }

        Point _point;
        bool _marked, _tooBig;      // this turn has changed something; and the place it changed was too big to note
        List<KeyValuePair<Prop, bool>> _inHand;     // while a place is put back: what was held in it, and whether in the right hand
        Pose _heldLeft, _heldRight;

        /// <summary>Whose hands what was held goes back to. Without them it waits within reach.</summary>
        public Rig Rig;
        /// <summary>What was asked for in the turn being played, once that is known.</summary>
        public string Asked;
        /// <summary>The place is as it was before the last change. After the user has been told.</summary>
        public event Action Undone;

        public bool CanUndo => _point != null;
        /// <summary>Why there is nothing to undo, for the user.</summary>
        public string NoUndo => _tooBig ? "that cannot be undone: the place was too big to note first" : "there is nothing to undo: only the last change can be taken back, once";

        /// <summary>A turn is about to be played.</summary>
        public void BeginTurn(string asked)
        {
            Asked = asked;
            _marked = false;
            _turning = true;
            if (!string.IsNullOrEmpty(asked)) Asking = null;     // that was the answer, and it was sent with it. What a story does by itself is none
        }

        /// <summary>The turn is about to change the place. The first time in a turn, how it is now is noted.</summary>
        public void Mark()
        {
            if (_marked) return;
            _marked = true;
            _tooBig = Ledger.Count > MaxNoted;
            _point = _tooBig ? null : new Point { Name = Current, Asked = Asked, Ledger = Ledger.Copy(), State = Lines(out _) };
            if (_point == null || Rig == null) return;
            if (Rig.LeftGrabber != null) _point.Left = Rig.LeftGrabber.Hold;
            if (Rig.RightGrabber != null) _point.Right = Rig.RightGrabber.Hold;
        }

        /// <summary>There is no going back from here: everything was started over.</summary>
        public void ForgetUndo() { _point = null; _tooBig = false; }

        /// <summary>Takes back the last turn that changed the place. True when that was begun; the caller has stopped what was in hand.</summary>
        public bool Undo()
        {
            if (Loading || _point == null) return false;
            Loading = true;
            _loading = StartCoroutine(PutBack(_point));
            _point = null;
            return true;
        }

        IEnumerator PutBack(Point point)
        {
            // into words and out again, as if from a file: nothing in it is shared with what is taken down
            Task<List<Statement>> reading = Task.Run(() =>
            {
                var all = new List<Statement>();
                foreach (string line in point.Ledger.Lines()) if (Statement.TryParse(line, out Statement s)) all.Add(s);
                foreach (Dictionary<string, object> line in point.State) if (Statement.TryParse(MiniJson.Serialize(line), out Statement s)) all.Add(s);
                return all;
            });
            while (!reading.IsCompleted) yield return null;
            if (reading.IsFaulted)
            {
                SessionLog.Write("saves", "what", "undo", "error", reading.Exception.GetBaseException().Message);
                Loading = false;
                _loading = null;
                _world.Note("the last change could not be undone");
                yield break;
            }
            _inHand = new List<KeyValuePair<Prop, bool>>();
            _heldLeft = point.Left;
            _heldRight = point.Right;
            // the save it was called after may have been deleted since
            IEnumerator up = PutUp(reading.Result, point.Name != null && Find(point.Name, false, out _) != null ? point.Name : null);
            while (up.MoveNext()) yield return up.Current;
            _inHand = null;
            string asked = point.Asked;
            if (asked != null && asked.Length > 60) asked = asked.Substring(0, 57) + "...";
            _world.Note(string.IsNullOrEmpty(asked) ? "undone: what the story changed last" : Preferences.Spoken(asked) ? "undone: what you asked for last" : "undone: \"" + asked + "\"");
            Undone?.Invoke();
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
