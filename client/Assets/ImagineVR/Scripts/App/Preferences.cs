using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ImagineVR
{
    /// <summary>
    /// What the player prefers of everything that is built for them, in whatever place: a short list in their own words, in
    /// a file of its own on this headset. Those that are switched on go with each request and the server forgets them with
    /// it, so none is in a saved world, in what the server remembers of one, or in the session log.
    ///
    /// The list is changed by a `prefs` statement, which the server sends only for what the player said outright
    /// (prefs.py). Each change is told, and how to take it back.
    /// </summary>
    public sealed class Preferences
    {
        public const int Most = 12, MostLetters = 80;
        /// <summary>Letters of the header if all of them were on: it shares the room there is with what the headset says of the place.</summary>
        const int MostSaid = 1600;

        sealed class Kept
        {
            public string Text;
            public bool Firm;           // it rules something out, and holds whatever is asked for
            public bool On = true;
        }

        readonly List<Kept> _all = new List<Kept>();
        readonly string _path;
        readonly Action<string> _note;
        bool _unread;

        /// <summary>`note` tells the user: the terminal itself, as what the world notes goes into the log.</summary>
        public Preferences(string path, Action<string> note)
        {
            _path = path;
            _note = note;
            Read();
        }

        // ------------------------------------------------------------------ with each request

        /// <summary>Those that are switched on, for the request's header, or null when there are none.</summary>
        public string Header() => InWords(_all.FindAll(each => each.On));

        static string InWords(List<Kept> some)
        {
            if (some.Count == 0) return null;
            var said = new Dictionary<string, object>();
            foreach (bool firm in new[] { false, true })
            {
                var texts = new List<object>();
                foreach (Kept each in some) if (each.Firm == firm) texts.Add(each.Text);
                if (texts.Count > 0) said[firm ? "firm" : "soft"] = texts;
            }
            // a header is plain ASCII, and JSON has a way to write any other letter in it
            var plain = new StringBuilder();
            foreach (char c in MiniJson.Serialize(said))
                if (c < 127) plain.Append(c); else plain.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            return plain.ToString();
        }

        // ------------------------------------------------------------------ not in the log

        // the same words that make the server look for a preference (prefs.py)
        static readonly Regex Asked = new Regex(@"\bprefer(?:s|red|ences?)?\b|\bremember\b|\bby default\b"
            + @"|\b(?:every|any|all)(?: of)? (?:my |our |the )?(?:new )?(?:worlds?|places?|builds?|buildings?|creations?|time)\b|\bin (?:the )?future\b|\bi (?:always|never)\b"
            + @"|\b(?:always|never) (?:want|build|make|use|put|add|give|show|include|have|explain|tell|play|let|keep|start|say|talk|speak)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>These may be the words of someone who says what they prefer.</summary>
        public static bool Spoken(string text) => text != null && Asked.IsMatch(text);

        /// <summary>What the log may have of a line of the reply to this turn: of one that may repeat what they prefer, only what kind it was.</summary>
        public static string ForLog(Turn turn, Statement s, string line)
        {
            bool told = s.Op == "prefs" || turn.Private || turn.Preferred && (s.Op == "say" || s.Op == "think");
            return told ? "(" + s.Op + ", " + line.Length + " letters)" : s.LogLine(line);
        }

        // ------------------------------------------------------------------ seen and changed

        /// <summary>Told at the start: what goes for every place, so that nobody has to wonder why there is no combat.</summary>
        public void Offer()
        {
            if (_unread) _note("what you prefer could not be read, so nothing of it is held to: say \"remember that I prefer...\" to start again");
            string on = Listed(_all.FindAll(each => each.On), false);
            if (on != null) _note("in every place, as you prefer: " + on + ". Say \"show my preferences\" to change that");
        }

        /// <summary>A `prefs` statement.</summary>
        public void Handle(Statement s)
        {
            string text = Short(s.Str("text")), to = Short(s.Str("to"));
            switch (s.Str("act", "list"))
            {
                case "applied": Applied(s); break;
                case "add": Add(text, s.Flag("firm")); break;
                case "change": Change(text, to, s.Flag("firm")); break;
                case "remove":
                    if (Find(text, "remove", out Kept gone))
                    {
                        _all.Remove(gone);
                        Changed("no longer kept: " + gone.Text);
                    }
                    break;
                case "on": Switch(text, true); break;
                case "off": Switch(text, false); break;
                case "clear":
                    _all.Clear();
                    Changed("nothing is kept of what you prefer any more");
                    break;
                default: List(); break;
            }
        }

        static string Short(string text)
        {
            text = (text ?? "").Trim();
            return text.Length > MostLetters ? text.Substring(0, MostLetters).Trim() : text;
        }

        void Applied(Statement s)
        {
            var parts = new List<string>();
            foreach (KeyValuePair<string, string> kind in new Dictionary<string, string> { ["soft"] = "as you prefer: ", ["firm"] = "ruled out by you: ", ["aside"] = "not this once: " })
            {
                var texts = new List<string>();
                if (s.Fields.TryGetValue(kind.Key, out object given) && given is List<object> list)
                    foreach (object each in list) if (each is string text) texts.Add(text);
                if (texts.Count > 0) parts.Add(kind.Value + string.Join(", ", texts));
            }
            if (parts.Count > 0) _note(string.Join("; ", parts));
        }

        void Add(string text, bool firm)
        {
            if (text.Length == 0) { List(); return; }
            Kept one = _all.Find(each => Saves.Key(each.Text) == Saves.Key(text));
            bool on = one == null || one.On;
            if (one == null)
            {
                one = new Kept { Text = text, Firm = firm };
                _all.Add(one);
                if (Crowded()) { _all.Remove(one); return; }
            }
            one.On = true;
            Changed((on ? "kept for every place" : "on again") + ": " + text + (one.Firm ? ", whatever is asked for" : "") + ". Say \"turn off preference " + (_all.IndexOf(one) + 1) + "\" to do without it");
        }

        void Change(string text, string to, bool firm)
        {
            if (to.Length == 0 || !Find(text, "change", out Kept one)) return;
            Kept other = _all.Find(each => each != one && Saves.Key(each.Text) == Saves.Key(to));
            string was = one.Text;
            bool held = one.Firm;
            one.Text = to;
            one.Firm = firm;
            if (Crowded()) { one.Text = was; one.Firm = held; return; }
            if (other != null) _all.Remove(other);
            Changed("instead of \"" + was + "\", from now on: " + to + (one.On ? "" : " (off)"));
        }

        void Switch(string text, bool on)
        {
            if (text.Length == 0)
            {
                if (_all.Count == 0) { List(); return; }
                foreach (Kept each in _all) each.On = on;
                Changed("all that you prefer is " + (on ? "on" : "off, and kept: say \"turn my preferences on\" to have it again"));
                return;
            }
            if (!Find(text, on ? "turn on" : "turn off", out Kept one)) return;
            one.On = on;
            Changed(on ? "on: " + one.Text : "off, and kept: " + one.Text + ". Say \"turn on preference " + (_all.IndexOf(one) + 1) + "\" to have it again");
        }

        /// <summary>There is no room for all of these, and the user has been told.</summary>
        bool Crowded()
        {
            if (_all.Count <= Most && InWords(_all).Length <= MostSaid) return false;
            _note("that was not kept: there is no room for more. Say \"show my preferences\", and remove one first");
            return true;
        }

        /// <summary>The one they mean, by its number in the list or its words. When it could be more than one, or is none, that is told and nothing done.</summary>
        bool Find(string text, string what, out Kept one)
        {
            string key = Saves.Key(text);
            if (int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number >= 1 && number <= _all.Count) { one = _all[number - 1]; return true; }
            one = _all.Find(each => Saves.Key(each.Text) == key);
            if (one != null) return true;
            List<Kept> like = key.Length == 0 ? new List<Kept>() : _all.FindAll(each => Saves.Near(key, Saves.Key(each.Text)));
            if (like.Count == 1) { one = like[0]; return true; }
            if (_all.Count == 0) { List(); return false; }
            _note((like.Count > 1 ? "that could be any of these: " + Listed(like, true) : "you have no such preference. There are: " + Listed(_all, true))
                + ". Say it with its number, as in \"" + what + " preference " + (_all.IndexOf(like.Count > 1 ? like[0] : _all[0]) + 1) + "\"");
            return false;
        }

        void List()
        {
            _note(_all.Count == 0 ? "nothing is kept of what you prefer: say \"remember that I prefer quiet places\", or \"never build me any combat\""
                : "what you prefer: " + Listed(_all, true) + ". Each can be turned off, changed or removed by its number, as in \"turn off preference 1\"");
        }

        string Listed(List<Kept> some, bool numbered)
        {
            var said = new List<string>();
            foreach (Kept each in some)
                said.Add((numbered ? _all.IndexOf(each) + 1 + " " : "") + each.Text + (each.Firm ? " (whatever is asked for)" : "") + (each.On ? "" : " (off)"));
            return said.Count > 0 ? string.Join(numbered ? "; " : ", ", said) : null;
        }

        // ------------------------------------------------------------------ on the disk

        void Read()
        {
            try
            {
                if (!File.Exists(_path)) return;
                Dictionary<string, object> file = MiniJson.ParseObject(File.ReadAllText(_path));
                if (file == null || !file.TryGetValue("preferences", out object kept) || !(kept is List<object> list)) { _unread = true; return; }
                foreach (object each in list)
                {
                    if (!(each is Dictionary<string, object> one) || !one.TryGetValue("text", out object text) || Short(text as string).Length == 0 || _all.Count == Most) continue;
                    _all.Add(new Kept { Text = Short(text as string), Firm = one.TryGetValue("firm", out object firm) && firm is true, On = one.TryGetValue("on", out object on) && on is true });
                }
            }
            catch (Exception) { _unread = true; }
        }

        /// <summary>Written down, whole or not at all, and then told.</summary>
        void Changed(string told)
        {
            bool written = true;
            try
            {
                if (_all.Count == 0) File.Delete(_path);
                else
                {
                    var list = new List<object>();
                    foreach (Kept each in _all) list.Add(new Dictionary<string, object> { ["text"] = each.Text, ["firm"] = each.Firm, ["on"] = each.On });
                    Directory.CreateDirectory(Path.GetDirectoryName(_path));
                    string temporary = _path + ".tmp";
                    File.WriteAllText(temporary, MiniJson.Serialize(new Dictionary<string, object> { ["preferences"] = list }));
                    try { File.Replace(temporary, _path, null); }
                    catch (Exception e) when (e is IOException || e is PlatformNotSupportedException)       // there was none, or this disk cannot
                    {
                        File.Delete(_path);
                        File.Move(temporary, _path);
                    }
                }
            }
            catch (Exception e)
            {
                written = false;
                SessionLog.Write("preferences", "error", e.GetType().Name);
            }
            _note(told + (written ? "" : ". That could not be written down, so it holds only until the app is closed"));
        }
    }
}
