using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What became of the statements the world was given, where that is not simply what they say: something
    /// else stands in for an asset, there was no room or no ground for it, or a fault stopped it. Every turn
    /// tells the server this, and how far into which reply the world has got, so that the AI knows what the
    /// user sees (the other half is imagine/feedback.py). Nothing waits for it, and it is never news to be
    /// added up but all that is so now: sent again, or lost, it does no harm.
    /// </summary>
    public sealed class Outcomes
    {
        /// <summary>Remembered at most, and letters sent at most: the latest troubles, then the latest of the rest.</summary>
        public const int Most = 48, MostLetters = 2000;
        /// <summary>Up to this many of something may be a number the user asked for: then the server hears of each that is not there.</summary>
        const int Counted = 20;

        sealed class Outcome
        {
            public Statement Of;
            public string Key, Did, Used, Why;
            public Vector3? At;
            public int Stand = -1;      // how many of a scatter there are, when that is fewer than it says
            public float? Rot;          // its `rot_y`, once it has been moved by itself
            public bool Idle, Fault;
            public (int Turn, int Line) By;
        }

        /// <summary>What became of one statement, for the user to be told (see Recap). `Did` is null when that is simply what it says; `Stand` as for the server, or -1.</summary>
        public struct Result { public string Did, Used, Why; public int Stand; public bool Idle, Fault; }

        readonly List<Outcome> _kept = new List<Outcome>();     // latest last, one for each key
        readonly Dictionary<string, (int, int)> _by = new Dictionary<string, (int, int)>();     // the line of which reply put each thing there
        Outcome _now;           // what is becoming of the statement being applied
        (int Turn, int Line) _played;   // the last one from the server that was
        /// <summary>The last statement did nothing to what stands: nothing was there for it to change, or no room for what it was to put there. (Of one with an id that was in use, what was there may have gone.)</summary>
        public bool Idle => Last.Idle;
        /// <summary>What became of the last statement.</summary>
        public Result Last { get; private set; }
        string _session;        // the conversation of the last request
        int _since;             // and the first request in it: a line of any before it means nothing there

        /// <summary>A statement begins to be applied. What it is within, if anything, is handed to `End`.</summary>
        public object Begin(Statement s)
        {
            Outcome outer = _now;
            _now = new Outcome { Of = s, Key = KeyOf(s), By = (s.Turn, s.Line) };
            if (s.Turn > 0)
            {
                if (_now.By.CompareTo(_played) > 0) _played = _now.By;
            }
            // what is put up again by the headset (a `reset`) still stands by the line that first put it there
            else if (_now.Key != null && _by.TryGetValue(_now.Key, out (int, int) by)) _now.By = by;
            if (_now.Key != null && s.Turn >= 0 && Stands(s.Op)) _by[_now.Key] = _now.By;
            return outer;
        }

        public void End(object outer)
        {
            Outcome done = _now;
            _now = (Outcome)outer;
            if (_now == null && done != null) Last = new Result { Did = done.Did, Used = done.Used, Why = done.Why, Stand = done.Stand, Idle = done.Idle, Fault = done.Fault };
            if (done == null || done.Key == null) return;
            // what a rule does is not what the server asked for, and is told to nobody: but it may have put there what was missing
            bool own = done.Of.Turn < 0;
            if (own && (done.Did == "failed" || done.Did == "skipped" || !Stands(done.Of.Op))) return;
            _kept.RemoveAll(o => o.Key == done.Key);        // whatever it was before, this is what it is now
            if (done.Key.StartsWith("thing:", StringComparison.Ordinal)) _kept.RemoveAll(o => o.Key == "modify:" + done.Key.Substring(6));
            if (done.Did == null || own) return;
            Keep(done);
        }

        void Keep(Outcome one)
        {
            _kept.Add(one);
            if (_kept.Count <= Most) return;
            int least = _kept.FindIndex(o => o.Did == "placed");
            _kept.RemoveAt(Mathf.Max(least, 0));
        }

        public void Clear() { _kept.Clear(); _by.Clear(); }

        /// <summary>The first of these, by the names the server has for them, that is not there: nothing has put it there yet, or what was to did nothing. Null when all are.</summary>
        public string Wanting(IEnumerable<string> keys)
        {
            foreach (string key in keys)
                if (!_by.ContainsKey(key) || _kept.Exists(o => o.Key == key && (o.Did == "failed" || o.Did == "skipped"))) return key;
            return null;
        }

        /// <summary>The statement did nothing, and why, in a few words the AI can act on.</summary>
        public void Skipped(Statement s, string why) { if (_now != null && _now.Of == s) { _now.Did = "skipped"; _now.Why = why; _now.Idle = true; } }

        /// <summary>It was not done, or not all of it. `idle`: none of it. `fault`: by a mistake of ours, and `why` is not for the user to read.</summary>
        public void Failed(string why, bool idle = false, bool fault = false) { if (_now != null) { _now.Did = "failed"; _now.Why = why; _now.Used = null; _now.At = null; _now.Idle = idle; _now.Fault = fault; } }

        /// <summary>
        /// Something stands there, or `problem` says why nothing does: see World.Placed. `stand` is how many of a scatter do. `moved` is
        /// where it is when it could not be where its statement put it: in the world's own metres, but for what is in a room in the room's.
        /// </summary>
        public void Placed(Statement s, string asked, AssetDef used, bool standIn, Vector3 position, string problem, int stand = -1, Vector3? moved = null)
        {
            if (_now == null || _now.Of != s) return;
            if (used == null || problem != null) { Skipped(s, problem ?? "nothing to place"); return; }
            if (standIn || Library.Asset(asked.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_')) == null) { _now.Did = "instead"; _now.Used = used.Id; }
            int count = s.Int("count", 12);
            if (stand >= 0 && stand < (count <= Counted ? count : count * 0.9f)) _now.Stand = stand;     // of a wood, one or two that found no room are not missed
            if (moved != null || Elsewhere(s, position)) _now.At = moved ?? position;
            if (_now.Did == null && (_now.At != null || _now.Stand >= 0)) _now.Did = "placed";
        }

        /// <summary>A thing that a statement put there has been put somewhere else since, or was to be and was not: this is where it stands, measured as for Placed, and its `rot_y` there.</summary>
        public void Moved(string id, Vector3 at, float rot)
        {
            string key = "thing:" + id;
            if (!_by.TryGetValue(key, out (int, int) by)) return;       // the server knows of no such thing
            Outcome one = _kept.Find(o => o.Key == key) ?? new Outcome { Key = key, By = by, Did = "placed" };
            _kept.Remove(one);
            one.At = at;
            one.Rot = rot;
            Keep(one);
        }

        /// <summary>
        /// Is it not where the server supposes? It knows a spawn by its `place` and `distance`, and not how much
        /// further off something big is stood, nor how high what flies. What goes along a path is where that goes.
        /// </summary>
        static bool Elsewhere(Statement s, Vector3 position)
        {
            string place = s.Str("place", "front");
            if (s.Op != "spawn" || s.Has("at") || s.Has("room") || s.TryPath("path", out _) || place == "center" || place == "above") return false;
            Vector3 off = position - s.Frame().position;
            return Mathf.Abs(new Vector2(off.x, off.z).magnitude - s.Num("distance", 4f)) > 1f || Mathf.Abs(position.y - s.Num("height")) > 1f;
        }

        /// <summary>Does it put something there, that the server remembers by its key, or only change what is?</summary>
        static bool Stands(string op)
        {
            switch (op)
            {
                case "road": case "zone": case "fx": case "joint": case "var": case "stage": case "when": case "make": case "sfx":
                case "spawn": case "scatter": case "give": return true;
                default: return Alone(op);
            }
        }

        /// <summary>There is one of these, and it needs no name.</summary>
        static bool Alone(string op)
        {
            switch (op)
            {
                case "sky": case "terrain": case "weather": case "ambience": case "physics": case "fog": case "light":
                case "player": case "ride": case "hud": case "music": case "structure": return true;
                default: return false;
            }
        }

        /// <summary>The name the server has for what a statement puts there; for one that only changes something, what it does and to what.</summary>
        static string KeyOf(Statement s)
        {
            if (Alone(s.Op)) return s.Op;
            string name = s.Str("id") ?? s.Str("name");
            switch (s.Op)
            {
                case "spawn": case "scatter": case "give": return name != null ? "thing:" + name : null;
                case "make": return "made:" + name;
                case "sfx": return "sound:" + name;
                default: return s.Op + ":" + name;
            }
        }

        /// <summary>One line for the server, as part of the request with this number, in no more than `most` letters. Plain ASCII: it goes in a header.</summary>
        public string Header(int turn, string session, int most = MostLetters)
        {
            // In another conversation the server was told of the place anew (a load, a stop, a server that had forgotten):
            // what stands does so by that account, which is line 0 of turn 0, and by no line of a reply before it.
            if (session != _session) { _session = session; _since = turn; }
            most = Mathf.Min(most, MostLetters) - 12;       // for the end of it
            var sb = new StringBuilder(128);
            sb.Append("{\"turn\":").Append(turn).Append(",\"played\":[").Append(_played.Turn).Append(',').Append(_played.Line).Append("],\"of\":[");
            bool any = false, more = false;
            for (int pass = 0; pass < 2; pass++)
                for (int i = _kept.Count - 1; i >= 0; i--)
                {
                    if (_kept[i].Did == "placed" != (pass == 1)) continue;
                    string one = Line(_kept[i]);
                    if (sb.Length + one.Length > most) { more = true; continue; }
                    if (any) sb.Append(',');
                    sb.Append(one);
                    any = true;
                }
            return sb.Append(more ? "],\"more\":1}" : "]}").ToString();
        }

        string Line(Outcome o)
        {
            (int Turn, int Line) by = o.By.Turn < _since ? (0, 0) : o.By;
            var sb = new StringBuilder(96);
            sb.Append("{\"k\":\"").Append(Plain(o.Key, 60)).Append("\",\"by\":[").Append(by.Turn).Append(',').Append(by.Line).Append("],\"did\":\"").Append(o.Did).Append('"');
            if (o.Used != null) sb.Append(",\"used\":\"").Append(Plain(o.Used, 40)).Append('"');
            if (o.At is Vector3 at)
                sb.AppendFormat(CultureInfo.InvariantCulture, o.Rot == null ? ",\"at\":[{0:0.##},{1:0.##},{2:0.##}]" : ",\"at\":[{0:0.###},{1:0.###},{2:0.###}]", at.x, at.y, at.z);
            if (o.Rot is float rot) sb.AppendFormat(CultureInfo.InvariantCulture, ",\"rot\":{0:0.##}", rot);
            if (o.Stand >= 0) sb.Append(",\"stand\":").Append(o.Stand);
            if (!string.IsNullOrEmpty(o.Why)) sb.Append(",\"why\":\"").Append(Plain(o.Why, 80)).Append('"');
            return sb.Append('}').ToString();
        }

        /// <summary>What may stand between quotes in a header as it is.</summary>
        static string Plain(string text, int most)
        {
            var sb = new StringBuilder(Mathf.Min(text.Length, most));
            foreach (char c in text)
            {
                if (sb.Length == most) break;
                sb.Append(c == '"' || c == '\\' ? '\'' : c < 32 || c > 126 ? ' ' : c);
            }
            return sb.ToString();
        }
    }
}
