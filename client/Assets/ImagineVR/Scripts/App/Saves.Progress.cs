using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Keeping what is done in a place between one request and the next: points, doors, what was carried
    /// off. Every little while the place is looked over, and written down as the headset's own copy if
    /// something has happened in it since that was last written. Named saves are the user's, and are never
    /// touched by this.
    ///
    /// It must not be seen. What has happened is only collected here, as for an undo; putting it into words
    /// and finding out whether they say anything new goes on beside the game. And there is one copy on its
    /// way to the disk at most, however slow the disk is.
    ///
    /// While a place is being changed by a turn, or taken down for another, it is not one to come back to. How it was
    /// just before that is, and stays so until the change is over: it is written down as soon as the change begins, if
    /// the disk does not have it yet, for a headset that is taken off may never let the app do anything again. How far
    /// a build had come by then is kept too, in a file of its own beside the whole place (`_begun`), and never over it.
    /// </summary>
    public sealed partial class Saves
    {
        /// <summary>How many seconds may go by before what was done is looked for. No more than this and one write are ever lost.</summary>
        public float KeepEvery = 30f;

        float _since;           // seconds since the place was last looked over
        bool _turning;          // a turn is being played
        Words _kept;            // the copy last written
        SaveWrite _keeping;     // and what became of it
        Task<Words> _looking;   // the place as it was a moment ago, being put into words
        int _lookedAt;          // which place that is
        bool _changing;         // the place is being changed by a turn, or another is being put up in its place
        Task<Words> _before;    // how it was before that, for as long as the disk is not known to have it
        bool _owed;             // it is not there, whatever was last written says of what it is
        Words _begun;           // how far the build had come when that was last written
        SaveWrite _beginning;   // and what became of it

        /// <summary>The place as it is at this moment, being put into words beside the game.</summary>
        Task<Words> InWordsSoon()
        {
            string name = Current ?? "last";
            Ledger ledger = Ledger.Copy();
            List<Dictionary<string, object>> state = Lines(out bool hurt);
            return Task.Run(() => InWords(name, ledger, state, hurt));
        }

        /// <summary>The place is about to be changed. As it is `now` it is what is kept until that is over.</summary>
        void Hold(Task<Words> now)
        {
            if (_changing) return;
            _changing = true;
            _looking = null;        // older than this
            _begun = null;
            if (_folder == null || !Ledger.HasPlace) return;        // what was whole before that may still be on its way
            _before = now;
            _owed = _dirty;
            _since = KeepEvery;     // at once
        }

        /// <summary>Has the whole place from before the change written down, unless the disk has it. When the app is being `left`, whatever there is to wait for is waited for.</summary>
        void KeepWhole(bool left = false)
        {
            if (_before == null) return;
            if (left) { try { _before.Wait(); } catch (AggregateException) { } }
            else if (!_before.IsCompleted || _since < KeepEvery || _keeping != null && !_keeping.Settled) return;
            if (_before.IsFaulted) SessionLog.Write("saves", "what", "whole", "error", _before.Exception.GetBaseException().Message);
            else if (_owed || Differs(_before.Result, _kept))
            {
                _owed = false;
                KeepAuto(_before.Result, true);
                return;     // and once that is known to have worked it is let go
            }
            _before = null;
        }

        /// <summary>What there is of a place that is still being built goes beside the whole one.</summary>
        void KeepBegun()
        {
            if (_folder == null || !Ledger.HasPlace) return;
            Words words = InWords(Current ?? "last");
            if (_beginning != null && _beginning.Error == null && !Differs(words, _begun)) return;
            _begun = new Words { Mark = words.Mark, At = words.At };
            _beginning = Write(PathOf(AutoFile + Begun), words, false);
        }

        void KeepProgress()
        {
            _since += Time.deltaTime;
            KeepWhole();
            if (_looking != null)
            {
                if (!_looking.IsCompleted) return;
                Task<Words> looked = _looking;
                _looking = null;
                if (looked.IsFaulted) { SessionLog.Write("saves", "what", "progress", "error", looked.Exception.GetBaseException().Message); return; }
                // it may have been left in the meantime
                if (_lookedAt == _place && !Unsettled && (_dirty || Differs(looked.Result, _kept))) KeepAuto(looked.Result);
                return;
            }
            if (_since < KeepEvery || Unsettled || _folder == null || !Ledger.HasPlace) return;
            if (_keeping != null && !_keeping.Settled) return;
            _since = 0f;
            _lookedAt = _place;
            _looking = InWordsSoon();
        }

        /// <summary>The place is being put up or changed, and is not one to come back to until that is over. The whole copy there is stays.</summary>
        bool Unsettled => Loading || _resetting || _changing;

        // ------------------------------------------------------------------ has anything happened?

        /// <summary>Metres. Nobody stands quite still, and whoever has gone no further than this from where they were written down has gone nowhere.</summary>
        const float Strolled = 1f;

        static bool Differs(Words now, Words then) => then == null || now.Mark != then.Mark || Vector3.Distance(now.At, then.At) > Strolled;

        // what goes on by itself, whether or not anybody does anything: how long a stage has lasted, how long is still to wait
        static readonly HashSet<string> Clocks = new HashSet<string> { "elapsed", "down", "in" };

        /// <summary>
        /// A number for what these say, but for where the user is. It is the same as long as nothing has happened: a
        /// clock that goes on, and a thing that trembles where it lies, are nothing. What the clocks say has a number of its own.
        /// </summary>
        static ulong MarkOf(List<string> lines, List<Dictionary<string, object>> state, out Vector3 at, out ulong clocks)
        {
            at = Vector3.zero;
            ulong mark = 14695981039346656037;
            clocks = mark;
            foreach (string line in lines) Mix(ref mark, line);
            foreach (Dictionary<string, object> line in state)
            {
                object kind = line.TryGetValue("k", out object k) ? k : null;
                Dictionary<string, object> said = line;
                if (kind is "user")
                {
                    Statement user = Statement.Wrap(line);
                    at = user.Vec("at", Vector3.zero) + Vector3.up * user.Num("alt");
                    said = new Dictionary<string, object>(line);
                    said.Remove("at");
                    said.Remove("alt");
                }
                Mix(ref mark, said, kind is "game" ? 1000.0 : 10.0, ref clocks);     // the points are what they are; places are in metres
            }
            return mark;
        }

        static void Mix(ref ulong mark, object value, double fine, ref ulong clocks)
        {
            switch (value)
            {
                case null: Mix(ref mark, "~"); break;
                case string text: Mix(ref mark, text); break;
                case bool yes: Mix(ref mark, yes ? "+" : "-"); break;
                case IDictionary<string, object> fields:
                    foreach (KeyValuePair<string, object> pair in fields)
                    {
                        if (Clocks.Contains(pair.Key)) { Mix(ref clocks, pair.Value, 10.0, ref clocks); continue; }
                        Mix(ref mark, pair.Key);
                        Mix(ref mark, pair.Value, fine, ref clocks);
                    }
                    Mix(ref mark, "}");
                    break;
                case System.Collections.IEnumerable list:
                    foreach (object one in list) Mix(ref mark, one, fine, ref clocks);
                    Mix(ref mark, "]");
                    break;
                case IConvertible number:
                    // (as a whole number of steps, so that nothing and less than nothing are the same)
                    ulong steps = unchecked((ulong)(long)Math.Round(Math.Min(Math.Max(number.ToDouble(null) * fine, -9e15), 9e15)));
                    for (int i = 0; i < 64; i += 16) mark = unchecked((mark ^ (steps >> i & 0xFFFF)) * 1099511628211);
                    break;
            }
        }

        static void Mix(ref ulong mark, string text)
        {
            foreach (char c in text) mark = unchecked((mark ^ c) * 1099511628211);
            mark = unchecked((mark ^ 0x1FFFF) * 1099511628211);     // where one ends and the next begins
        }
    }
}
