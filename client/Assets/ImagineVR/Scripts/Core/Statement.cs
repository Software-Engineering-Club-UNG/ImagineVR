using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// One line of ImagineScript: an operation name and its fields.
    /// Unknown fields are simply never read, which is what makes the language forward compatible.
    /// </summary>
    public sealed class Statement
    {
        /// <summary>Which version of the language this app plays. The catalog says it, and a service of another version is not talked to.</summary>
        public const int Language = 3;

        public string Op;
        public Dictionary<string, object> Fields;
        /// <summary>The id the world made up for what this statement made, when it named none (see Saves).</summary>
        public string AutoId;
        /// <summary>
        /// What a `modify` turned out to be about, once the world has played it: the ids of the things it changed, and of each
        /// that is stretched to [w,h,d] and was resized, how big that left it. Null for one that is not (see Ledger.Change).
        /// </summary>
        public Dictionary<string, List<object>> Changed;
        /// <summary>The scatters a `modify` had filled anew, by id, and what their own statements now say of how they fell (see ObjectSystem.Populate).</summary>
        public Dictionary<string, object> Refilled;
        /// <summary>The things it put somewhere else, by id, and what their own statements now say of where they are (see ObjectSystem.Put).</summary>
        public Dictionary<string, Dictionary<string, object>> Moved;
        /// <summary>The line it was of the reply to which request, when it came from the server; 0 when it did not, and -1 for a rule's (see Outcomes).</summary>
        public int Turn, Line;

        static readonly HashSet<string> StreamOps = new HashSet<string> { "transcript", "status", "note", "think", "error", "done" };
        static readonly HashSet<string> WorldOps = new HashSet<string>
        {
            "say", "clear", "sky", "light", "fog", "terrain", "weather", "physics",
            "spawn", "scatter", "give", "ride", "player", "modify", "arrange", "remove", "ambience",
            "make", "when", "structure", "door",
            // the third version (play-v1)
            "road", "zone", "var", "hud", "stage", "fx", "sfx", "music", "speak", "narrate", "story",
            "joint", "sculpt", "saves", "style", "prefs", "history",
        };

        public bool IsStream => StreamOps.Contains(Op);
        public bool IsWorld => WorldOps.Contains(Op);

        /// <summary>The statement as printed in a log, without the wearer’s position.</summary>
        public string LogLine(string original = null)
        {
            if (!Has("frame")) return original ?? MiniJson.Serialize(Fields);
            var publicFields = new Dictionary<string, object>(Fields);
            publicFields.Remove("frame");
            return MiniJson.Serialize(publicFields);
        }

        public static bool TryParse(string line, out Statement statement)
        {
            statement = null;
            if (string.IsNullOrWhiteSpace(line)) return false;
            string text = line.Trim();
            if (text.Length < 2 || text[0] != '{') return false;
            var fields = MiniJson.ParseObject(text);
            if (fields == null || !fields.TryGetValue("op", out object op) || !(op is string name) || name.Length == 0)
                return false;
            statement = new Statement { Op = name.ToLowerInvariant(), Fields = fields };
            return true;
        }

        /// <summary>A view of a nested object (a part, a `fires`, an action) with the same accessors as a statement.</summary>
        public static Statement Wrap(Dictionary<string, object> fields) => new Statement { Op = "", Fields = fields ?? new Dictionary<string, object>() };

        public Vector3 Vec(string key, Vector3 fallback) => TryVec3(key, out Vector3 v) ? v : fallback;

        /// <summary>Makes a wrapped object (a rule's action) into a statement of this operation, to be applied like one the server sent.</summary>
        public Statement WithOp(string op)
        {
            Op = op;
            Fields["op"] = op;
            return this;
        }

        public List<Dictionary<string, object>> ObjList(string key)
        {
            var result = new List<Dictionary<string, object>>();
            if (Fields.TryGetValue(key, out object v) && v is List<object> list)
                foreach (object item in list) if (item is Dictionary<string, object> d) result.Add(d);
            return result;
        }

        public static Statement Make(string op, params object[] keyValues)
        {
            var fields = new Dictionary<string, object> { ["op"] = op };
            for (int i = 0; i + 1 < keyValues.Length; i += 2) fields[(string)keyValues[i]] = keyValues[i + 1];
            return new Statement { Op = op, Fields = fields };
        }

        public bool Has(string key) => Fields.TryGetValue(key, out object v) && v != null;

        /// <summary>Does it say that there is to be none of this? A `modify` says so with a null; what it leaves out stays as it is.</summary>
        public bool Clears(string key) => Fields.TryGetValue(key, out object v) && v == null;

        public string Str(string key, string fallback = null)
        {
            if (Fields.TryGetValue(key, out object v) && v != null)
            {
                if (v is string s) return s;
                if (v is double d) return d.ToString(CultureInfo.InvariantCulture);
            }
            return fallback;
        }

        public float Num(string key, float fallback = 0f)
        {
            if (Fields.TryGetValue(key, out object v)) return ToFloat(v, fallback);
            return fallback;
        }

        public int Int(string key, int fallback = 0) => Mathf.RoundToInt(Num(key, fallback));

        /// <summary>The most that a seed of the server's is. A larger one, or one below nought, was written by a world itself (`Seed`), and the server doesn't know it.</summary>
        public const int MostSeed = 99999;

        /// <summary>
        /// What all that is left to chance in this statement is drawn from. One that says nothing of it gets `own`, and says so from then on: that is made of a
        /// name, and nobody promises that another device makes the same number of it.
        /// </summary>
        public int Seed(int own)
        {
            if (!Fields.TryGetValue("seed", out object v)) { Fields["seed"] = (double)own; return own; }
            return v is double d && System.Math.Abs(d) <= int.MaxValue ? (int)System.Math.Round(d) : Int("seed");
        }

        public bool Flag(string key, bool fallback = false)
        {
            if (Fields.TryGetValue(key, out object v))
            {
                if (v is bool b) return b;
                if (v is string s) return s.ToLowerInvariant() == "true";
            }
            return fallback;
        }

        /// <summary>Transition time in seconds.</summary>
        public float T(float fallback = 1.5f, float longest = 6f) => Mathf.Clamp(Num("t", fallback), 0.2f, longest);

        /// <summary>
        /// Where the user stood, and which way they faced, when this was asked for. The positions
        /// in a statement are written as if the user were at the origin facing +Z; the server adds
        /// `frame: [x, z, yaw]` when they were somewhere else, so that "in front of me" is in
        /// front of them and not in front of the middle of the world. No frame is the world's own.
        /// </summary>
        public Pose Frame()
        {
            if (Fields.TryGetValue("frame", out object v) && v is List<object> f && f.Count == 3)
                return new Pose(new Vector3(Coord(f[0]), 0f, Coord(f[1])), Quaternion.Euler(0f, Coord(f[2]), 0f));
            return Pose.identity;
        }

        /// <summary>A position written relative to the user, as a position in the world.</summary>
        public static Vector3 InWorld(Pose frame, Vector3 local) => frame.rotation * local + frame.position;

        /// <summary>Reads a list of [x, y, z] points, placed in the world. False unless there are at least two.</summary>
        public bool TryPath(string key, out List<Vector3> points)
        {
            points = new List<Vector3>();
            if (!Fields.TryGetValue(key, out object v) || !(v is List<object> list)) return false;
            Pose frame = Frame();
            foreach (object item in list)
            {
                if (item is List<object> p && p.Count == 3) points.Add(InWorld(frame, new Vector3(Coord(p[0]), Coord(p[1]), Coord(p[2]))));
            }
            return points.Count >= 2;
        }

        public bool TryColor(string key, out Color color)
        {
            color = Color.white;
            return Fields.TryGetValue(key, out object v) && v is string s && TryParseColor(s, out color);
        }

        public bool TryVec3(string key, out Vector3 value)
        {
            value = Vector3.zero;
            if (Fields.TryGetValue(key, out object v) && v is List<object> list && list.Count == 3)
            {
                value = new Vector3(Coord(list[0]), Coord(list[1]), Coord(list[2]));
                return true;
            }
            return false;
        }

        /// <summary>Reads either a single number or a [min, max] pair.</summary>
        public bool TryRange(string key, out float min, out float max)
        {
            min = max = 0f;
            if (!Fields.TryGetValue(key, out object v) || v == null) return false;
            if (v is List<object> list && list.Count == 2)
            {
                min = ToFloat(list[0], 0);
                max = ToFloat(list[1], 0);
                if (min > max) { float swap = min; min = max; max = swap; }
                return true;
            }
            if (v is double)
            {
                min = max = ToFloat(v, 0);
                return true;
            }
            return false;
        }

        /// <summary>Reads a scale that is either one number or [x, y, z].</summary>
        public Vector3 Scale(string key, float fallback = 1f)
        {
            if (TryVec3(key, out Vector3 vec)) return vec;
            float s = Num(key, fallback);
            return new Vector3(s, s, s);
        }

        public List<string> StrList(string key)
        {
            var result = new List<string>();
            if (Fields.TryGetValue(key, out object v))
            {
                if (v is List<object> list)
                {
                    foreach (object item in list) if (item is string s) result.Add(s.ToLowerInvariant());
                }
                else if (v is string single) result.Add(single.ToLowerInvariant());
            }
            return result;
        }

        public Dictionary<string, object> Obj(string key)
        {
            return Fields.TryGetValue(key, out object v) ? v as Dictionary<string, object> : null;
        }

        // NaN, infinity and numbers too big to do sums with are not numbers: one of them in a position or a
        // force puts a thing nowhere, and PhysX carries that on to whatever it touches
        static float ToFloat(object v, float fallback)
        {
            float f;
            if (v is double d) f = (float)d;
            else if (!(v is string s && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f))) return fallback;
            return float.IsFinite(f) ? Mathf.Clamp(f, -1e9f, 1e9f) : fallback;
        }

        /// <summary>One number of a position, a size or a turn: held within ten kilometres.</summary>
        static float Coord(object v) => Mathf.Clamp(ToFloat(v, 0f), -1e4f, 1e4f);

        public static bool TryParseColor(string text, out Color color)
        {
            color = Color.white;
            if (string.IsNullOrEmpty(text)) return false;
            string hex = text.Trim().TrimStart('#');
            if (hex.Length == 3) hex = new string(new[] { hex[0], hex[0], hex[1], hex[1], hex[2], hex[2] });
            if (hex.Length != 6) return false;
            if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)) return false;
            color = new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1f);
            return true;
        }

        // ------------------------------------------------------------------ terminal text

        static readonly string[] Shown =
        {
            "preset", "type", "palette", "material", "asset", "name", "kind", "event", "target", "loop", "count", "area", "place", "distance",
            "density", "size", "intensity", "gravity", "stars", "clouds", "moon", "aurora", "nebula",
            "sun_elevation", "height", "on", "ids", "move", "turn", "scale", "tint", "color", "motion", "physics", "keep", "id",
        };

        /// <summary>How the statement reads as a tool call in the terminal, e.g. "sky(preset: golden_hour)".</summary>
        public string ToToolCall(int maxLength = 58)
        {
            var sb = new StringBuilder();
            sb.Append(Op).Append('(');
            bool first = true;
            string lead = LeadField();
            if (lead != null)
            {
                string leadText = Str(lead, "");
                if (Op == "scatter" && Has("count")) leadText += " × " + Int("count");
                if (Op == "make" && Fields.TryGetValue("parts", out object made) && made is List<object> madeParts) leadText += ", " + madeParts.Count + " parts";
                sb.Append(leadText);
                first = false;
            }
            foreach (string key in Shown)
            {
                if (key == lead || !Has(key)) continue;
                if (Op == "scatter" && key == "count") continue;
                if (key == "id" && Op != "modify" && Op != "remove") continue;
                string value = FormatValue(Fields[key]);
                if (value == null) continue;
                string part = (key == "id" ? "" : key + ": ") + value;
                if (sb.Length + part.Length + 3 > maxLength) { sb.Append(first ? "" : ", ").Append('…'); break; }
                if (!first) sb.Append(", ");
                sb.Append(part);
                first = false;
            }
            sb.Append(')');
            return sb.ToString();
        }

        string LeadField()
        {
            switch (Op)
            {
                case "sky": return Has("preset") ? "preset" : null;
                case "terrain": return Has("type") ? "type" : null;
                case "weather": return "type";
                case "make": return "name";
                case "joint": return "kind";
                case "when": return "event";
                case "ride":
                case "spawn":
                case "scatter":
                case "give": return "asset";
                case "ambience": return "loop";
                case "saves": case "prefs": case "history": return "act";
                case "style": return Has("look") ? "look" : null;
                default: return null;
            }
        }

        static string FormatValue(object v)
        {
            switch (v)
            {
                case string s: return s;
                case bool b: return b ? "true" : "false";
                case double d: return System.Math.Round(d, 2).ToString(CultureInfo.InvariantCulture);
                case List<object> list:
                    var parts = new List<string>();
                    foreach (object item in list) parts.Add(FormatValue(item) ?? "?");
                    return "[" + string.Join(",", parts) + "]";
                case Dictionary<string, object> named:
                    var pairs = new List<string>();
                    foreach (KeyValuePair<string, object> pair in named) pairs.Add(pair.Key + " " + (FormatValue(pair.Value) ?? "?"));
                    return string.Join(" ", pairs);
                default: return null;
            }
        }
    }

    public static class Ease
    {
        public static float Smooth(float t) { t = Mathf.Clamp01(t); return t * t * (3f - 2f * t); }
        public static float OutCubic(float t) { t = 1f - Mathf.Clamp01(t); return 1f - t * t * t; }
        public static float InCubic(float t) { t = Mathf.Clamp01(t); return t * t * t; }
        public static float InOutCubic(float t)
        {
            t = Mathf.Clamp01(t);
            return t < 0.5f ? 4f * t * t * t : 1f - Mathf.Pow(-2f * t + 2f, 3f) / 2f;
        }
        public static float OutBack(float t)
        {
            t = Mathf.Clamp01(t);
            const float c1 = 1.70158f, c3 = c1 + 1f;
            float u = t - 1f;
            return 1f + c3 * u * u * u + c1 * u * u;
        }
    }
}
