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

        void KeepProgress()
        {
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
            _since += Time.deltaTime;
            if (_since < KeepEvery || Unsettled || _folder == null || !Ledger.HasPlace) return;
            if (_keeping != null && !_keeping.Settled) return;
            _since = 0f;
            string name = Current ?? "last";
            Ledger ledger = Ledger.Copy();
            List<Dictionary<string, object>> state = Lines(out bool hurt);
            _lookedAt = _place;
            _looking = Task.Run(() => InWords(name, ledger, state, hurt));
        }

        /// <summary>The place is being put up or changed, and is not one to come back to until that is over. The whole copy there is stays.</summary>
        bool Unsettled => Loading || _resetting || _turning && _marked;

        // ------------------------------------------------------------------ has anything happened?

        /// <summary>Metres. Nobody stands quite still, and whoever has gone no further than this from where they were written down has gone nowhere.</summary>
        const float Strolled = 1f;

        static bool Differs(Words now, Words then) => then == null || now.Mark != then.Mark || Vector3.Distance(now.At, then.At) > Strolled;

        // what goes on by itself, whether or not anybody does anything: how long a stage has lasted, how long is still to wait
        static readonly HashSet<string> Clocks = new HashSet<string> { "elapsed", "down", "in" };

        /// <summary>
        /// A number for what these say, but for where the user is. It is the same as long as nothing has happened: a
        /// clock that goes on, and a thing that trembles where it lies, are nothing.
        /// </summary>
        static ulong MarkOf(List<string> lines, List<Dictionary<string, object>> state, out Vector3 at)
        {
            at = Vector3.zero;
            ulong mark = 14695981039346656037;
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
                Mix(ref mark, said, kind is "game" ? 1000.0 : 10.0);     // the points are what they are; places are in metres
            }
            return mark;
        }

        static void Mix(ref ulong mark, object value, double fine)
        {
            switch (value)
            {
                case null: Mix(ref mark, "~"); break;
                case string text: Mix(ref mark, text); break;
                case bool yes: Mix(ref mark, yes ? "+" : "-"); break;
                case IDictionary<string, object> fields:
                    foreach (KeyValuePair<string, object> pair in fields)
                    {
                        if (Clocks.Contains(pair.Key)) continue;
                        Mix(ref mark, pair.Key);
                        Mix(ref mark, pair.Value, fine);
                    }
                    Mix(ref mark, "}");
                    break;
                case System.Collections.IEnumerable list:
                    foreach (object one in list) Mix(ref mark, one, fine);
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
