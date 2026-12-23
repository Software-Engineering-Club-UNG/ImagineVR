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
        public const int Most = 48, MostLetters = 2400;

        sealed class Outcome
        {
            public Statement Of;
            public string Key, Did, Used, Why;
            public Vector3? At;
            public int Turn, Line;
        }

        readonly List<Outcome> _kept = new List<Outcome>();     // latest last, one for each key
        Outcome _now;           // what is becoming of the statement being applied
        int _turn, _line;       // the last one from the server that was
        string _session;        // the conversation the lines above belong to

        /// <summary>A statement begins to be applied. What it is within, if anything, is handed to `End`.</summary>
        public object Begin(Statement s)
        {
            Outcome outer = _now;
            _now = new Outcome { Of = s, Key = KeyOf(s), Turn = s.Turn, Line = s.Line };
            if (s.Turn > _turn || s.Turn == _turn && s.Line > _line) { _turn = s.Turn; _line = s.Line; }
            return outer;
        }

        public void End(object outer)
        {
            Outcome done = _now;
            _now = (Outcome)outer;
            if (done == null || done.Key == null) return;
            _kept.RemoveAll(o => o.Key == done.Key);        // whatever it was before, this is what it is now
            if (done.Key.StartsWith("thing:", StringComparison.Ordinal)) _kept.RemoveAll(o => o.Key == "modify:" + done.Key.Substring(6));
            if (done.Did == null) return;
            _kept.Add(done);
            if (_kept.Count <= Most) return;
            int least = _kept.FindIndex(o => o.Did == "placed");
            _kept.RemoveAt(Mathf.Max(least, 0));
        }

        public void Clear() { _kept.Clear(); }

        /// <summary>The statement did nothing, and why, in a few words the AI can act on.</summary>
        public void Skipped(Statement s, string why) { if (_now != null && _now.Of == s) { _now.Did = "skipped"; _now.Why = why; } }

        public void Failed(string why) { if (_now != null) { _now.Did = "failed"; _now.Why = why; _now.Used = null; _now.At = null; } }

        /// <summary>Something stands there, or `problem` says why nothing does: see World.Placed.</summary>
        public void Placed(Statement s, string asked, AssetDef used, bool standIn, Vector3 position, string problem)
        {
            if (_now == null || _now.Of != s) return;
            if (used == null || problem != null) { Skipped(s, problem ?? "nothing to place"); return; }
            if (standIn || Library.Asset(asked.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_')) == null) { _now.Did = "instead"; _now.Used = used.Id; }
            if (!Elsewhere(s, position)) return;
            _now.Did = _now.Did ?? "placed";
            _now.At = position;
        }

        /// <summary>
        /// Is it not where the server supposes? It knows a spawn by its `place` and `distance`, and not how much
        /// further off something big is stood, nor how high what flies.
        /// </summary>
        static bool Elsewhere(Statement s, Vector3 position)
        {
            string place = s.Str("place", "front");
            if (s.Op != "spawn" || s.Has("at") || s.Has("room") || place == "center" || place == "above") return false;
            Vector3 off = position - s.Frame().position;
            return Mathf.Abs(new Vector2(off.x, off.z).magnitude - s.Num("distance", 4f)) > 1f || Mathf.Abs(position.y - s.Num("height")) > 1f;
        }

        /// <summary>The name the server has for what a statement puts there; for one that only changes something, what it does and to what.</summary>
        static string KeyOf(Statement s)
        {
            string name = s.Str("id") ?? s.Str("name");
            switch (s.Op)
            {
                case "sky": case "terrain": case "weather": case "ambience": case "physics": case "fog": case "light":
                case "player": case "ride": case "hud": case "music": case "structure": return s.Op;
                case "spawn": case "scatter": case "give": return name != null ? "thing:" + name : null;
                case "make": return "made:" + name;
                case "sfx": return "sound:" + name;
                default: return s.Op + ":" + name;
            }
        }

        /// <summary>One line for the server, as part of the request with this number. Plain ASCII: it goes in a header.</summary>
        public string Header(int turn, string session)
        {
            if (session != _session)
            {
                // the server was told of the place anew: what stands does so by that account, and by no line of a reply
                if (_session != null) foreach (Outcome o in _kept) o.Turn = o.Line = 0;
                _session = session;
            }
            var sb = new StringBuilder(128);
            sb.Append("{\"turn\":").Append(turn).Append(",\"played\":[").Append(_turn).Append(',').Append(_line).Append("],\"of\":[");
            bool any = false;
            for (int pass = 0; pass < 2; pass++)
                for (int i = _kept.Count - 1; i >= 0; i--)
                {
                    if (_kept[i].Did == "placed" != (pass == 1)) continue;
                    string one = Line(_kept[i]);
                    if (sb.Length + one.Length + 3 > MostLetters) continue;
                    if (any) sb.Append(',');
                    sb.Append(one);
                    any = true;
                }
            return sb.Append("]}").ToString();
        }

        static string Line(Outcome o)
        {
            var sb = new StringBuilder(96);
            sb.Append("{\"k\":\"").Append(Plain(o.Key, 60)).Append("\",\"by\":[").Append(o.Turn).Append(',').Append(o.Line).Append("],\"did\":\"").Append(o.Did).Append('"');
            if (o.Used != null) sb.Append(",\"used\":\"").Append(Plain(o.Used, 40)).Append('"');
            if (o.At is Vector3 at)
                sb.AppendFormat(CultureInfo.InvariantCulture, ",\"at\":[{0:0.##},{1:0.##},{2:0.##}]", at.x, at.y, at.z);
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
