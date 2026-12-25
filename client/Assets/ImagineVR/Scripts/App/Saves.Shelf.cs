using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ImagineVR
{
    /// <summary>
    /// The saves as things that are named, renamed, thrown away and fetched back. All of it is done with the
    /// files as they are, whatever place is being played in, and after whatever is still being written.
    ///
    /// A save that is deleted goes into a bin with both of its files, and the last few deleted can be had
    /// back. How many, and not for how long, so that a headset with the wrong date does not empty it. The
    /// headset's own copies (`_auto`, `_last`) are no saves and never go there.
    /// </summary>
    public sealed partial class Saves
    {
        /// <summary>As many deleted saves are kept. One more, and the one deleted longest ago is gone.</summary>
        public const int MaxDeleted = 10;
        const string BinFolder = "deleted";
        const int MostListed = 6;

        /// <summary>What a load asks for when it is not a save by its name: where they were last, or the last of that which is whole.</summary>
        public const string Last = "last", LastWhole = "whole", ByName = "named";
        static readonly HashSet<string> LastWords = new HashSet<string> { "last", "last world", "last place", "autosave" };
        static readonly HashSet<string> UnfinishedWords = new HashSet<string> { "unfinished", "unfinished world", "unfinished place", "unfinished build", "unfinished one" };
        static readonly HashSet<string> WholeWords = new HashSet<string> { "last whole", "last whole world", "last whole place" };

        sealed class Binned
        {
            public string Path, Name;
            public int Number;      // goes up with each: the highest was deleted last
        }

        readonly List<Binned> _bin = new List<Binned>();       // the last deleted first

        /// <summary>
        /// What the user has just been asked about their saves, for the model, which would otherwise take the answer ("the
        /// ice castle") for something to build. Until the next turn is played.
        /// </summary>
        public string Asking { get; private set; }

        // ------------------------------------------------------------------ what is there

        static string Quoted(List<string> names)
        {
            var quoted = new List<string>();
            foreach (string name in names) if (quoted.Count < MostListed) quoted.Add("\"" + name + "\"");
            return string.Join(", ", quoted) + (names.Count > MostListed ? " and " + (names.Count - MostListed) + " more" : "");
        }

        /// <summary>Tells the user that it could be any of these, and the model that they were asked.</summary>
        void AskWhich(string note, string what, List<string> names)
        {
            _world.Note(note);
            var plain = new List<string>();
            foreach (string name in names) if (Plain(name) && plain.Count < MostListed) plain.Add(name);
            Asking = "the headset asked which world to " + what + (plain.Count > 0 ? ": " + string.Join(", ", plain) : "");
        }

        /// <summary>It travels in an HTTP header.</summary>
        static bool Plain(string name)
        {
            foreach (char c in name) if (c < 32 || c >= 127) return false;
            return true;
        }

        string NotSaved(string name, List<string> like, string what)
        {
            if (Key(name).Length == 0) return "say which one to " + what;
            return "nothing is saved as \"" + name + "\"" + (like.Count > 0 ? ". Say the whole name of the one you mean: " + Quoted(like) : "");
        }

        // ------------------------------------------------------------------ another name

        /// <summary>Calls a save something else. What is in it, and the copy before it, stay as they are, and it is still the one save.</summary>
        public bool Rename(string name, string to)
        {
            Flush();
            if (Key(name).Length == 0) name = Current;
            string path = Find(name, false, out string found, out List<string> like);
            if (path == null) { _world.Note(NotSaved(name, like, "rename")); return false; }
            if (Key(to).Length == 0) { _world.Note("say what \"" + found + "\" is to be called"); return false; }
            string other = Find(to, false, out string taken);
            if (other != null && other != path)
            {
                _world.Note("\"" + found + "\" was not renamed: there is another save called \"" + taken + "\". Choose another name, or rename that one first");
                return false;
            }
            if (!Guard("rename", () => Rewrite(path, to)))
            {
                _world.Note("could not rename \"" + found + "\": it is still there under that name");
                return false;
            }
            if (Key(Current) == Key(found)) Current = to;
            if (Key(_wanted) == Key(found)) _wanted = null;
            foreach (Change change in _past.Concat(_next)) if (Key(change.Place.Name) == Key(found)) change.Place.Name = to;
            Look();
            Refresh();
            _world.Note("\"" + found + "\" is now called \"" + to + "\"");
            return true;
        }

        /// <summary>Puts another name into both files of a save, each in one go. It has the name once the newest of them that says a name at all has it.</summary>
        void Rewrite(string path, string name)
        {
            bool done = false;
            foreach (string file in new[] { path, path + Before })
            {
                if (!File.Exists(file)) continue;
                string text = File.ReadAllText(file, Utf8);
                int end = text.IndexOf('\n');
                Dictionary<string, object> header = end > 0 ? MiniJson.ParseObject(text.Substring(0, end)) : null;
                if (header == null || !header.ContainsKey("imagine_save")) continue;
                header["name"] = name;
                try { Put(_folder, file, Utf8.GetBytes(MiniJson.Serialize(header) + text.Substring(end)), true); }
                catch (Exception e) when (done) { SessionLog.Write("saves", "what", "rename", "error", e.Message); }     // nobody asks the older one, while there is this
                done = true;
            }
            if (!done) throw new IOException("neither file says what it is");
        }

        // ------------------------------------------------------------------ deleted, and fetched back

        string BinPath => Path.Combine(_folder, BinFolder);

        /// <summary>Both files of a save to another place, or neither. The older goes first, so that the newest is somewhere at every moment.</summary>
        void Carry(string from, string to)
        {
            bool before = File.Exists(from + Before);
            if (before)
            {
                Step?.Invoke("move", from + Before);
                File.Move(from + Before, to + Before);
            }
            try
            {
                Step?.Invoke("move", from);
                if (File.Exists(from)) File.Move(from, to);
                else if (!before) throw new FileNotFoundException("it is not there", from);
            }
            catch (Exception)
            {
                if (before) File.Move(to + Before, from + Before);
                throw;
            }
            _whole.Remove(from);
            _whole.Remove(to);
        }

        /// <summary>Reads what has been deleted.</summary>
        void LookInBin()
        {
            _bin.Clear();
            Guard("bin", () =>
            {
                if (!Directory.Exists(BinPath)) return;
                var paths = new HashSet<string>();
                foreach (string file in Directory.GetFiles(BinPath))
                {
                    if (file.EndsWith(Extension, StringComparison.Ordinal)) paths.Add(file);
                    else if (file.EndsWith(Extension + Before, StringComparison.Ordinal)) paths.Add(file.Substring(0, file.Length - Before.Length));
                }
                foreach (string path in paths)
                {
                    // 12-w-castle.ndjson
                    string file = Path.GetFileNameWithoutExtension(path);
                    int dash = file.IndexOf('-');
                    if (dash <= 0 || !int.TryParse(file.Substring(0, dash), NumberStyles.None, CultureInfo.InvariantCulture, out int number)) continue;
                    _bin.Add(new Binned { Path = path, Number = number, Name = NameIn(path, file.Substring(dash + 1)) });
                }
                _bin.Sort((a, b) => b.Number.CompareTo(a.Number));
            });
        }

        /// <summary>Throws a save away: only by its exact name, as a near miss must not cost a world.</summary>
        public bool Delete(string name)
        {
            Flush();        // one still being written must not come back after it
            string path = Find(name, false, out string found, out List<string> like);
            if (path == null) { _world.Note(NotSaved(name, like, "delete")); return false; }
            bool gone = Guard("delete", () =>
            {
                Directory.CreateDirectory(BinPath);
                int number = _bin.Count > 0 ? _bin[0].Number + 1 : 1;
                Carry(path, Path.Combine(BinPath, number.ToString(CultureInfo.InvariantCulture) + "-" + Path.GetFileName(path)));
            });
            if (gone && Key(Current) == Key(found)) Current = null;
            if (gone) DropOlder(path);      // (before another save can have that file, and them with it)
            string last = null;
            if (gone)
            {
                Guard("left over", () => File.Delete(path + ".tmp"));
                LookInBin();
                while (_bin.Count > MaxDeleted)
                {
                    Binned oldest = _bin[_bin.Count - 1];
                    if (!Guard("bin", () => Erase(oldest.Path))) break;
                    last = oldest.Name;
                    _bin.RemoveAt(_bin.Count - 1);
                }
            }
            Look();
            Refresh();
            _world.Note(!gone ? "could not delete \"" + found + "\": it is still there"
                : "deleted \"" + found + "\". The last " + MaxDeleted + " deleted are kept: say \"bring back the deleted " + found + "\" to have it again" +
                  (last != null ? ". \"" + last + "\", deleted before them, is gone for good" : ""));
            return gone;
        }

        void ListDeleted()
        {
            var names = new List<string>();
            foreach (Binned one in _bin) names.Add(one.Name);
            _world.Note(names.Count == 0 ? "nothing deleted is kept" : "deleted (" + names.Count + "): " + string.Join(", ", names) + ". The last " + MaxDeleted + " are kept, and can be brought back");
        }

        /// <summary>The deleted save of this name, the last of them if there were more; with no name, the last one deleted.</summary>
        Binned InBin(string name, bool near, out List<string> like)
        {
            like = new List<string>();
            string key = Key(name);
            if (key.Length == 0) return near && _bin.Count > 0 ? _bin[0] : null;
            foreach (Binned one in _bin) if (Key(one.Name) == key) return one;
            Binned close = null;
            foreach (Binned one in _bin)
            {
                if (!Near(key, Key(one.Name)) || like.Exists(other => Key(other) == Key(one.Name))) continue;
                like.Add(one.Name);
                close = close ?? one;
            }
            return near && like.Count == 1 ? close : null;
        }

        /// <summary>Puts a deleted save back among the others, under another name if one is given. What is being played, and the headset's own copies, have no part in it.</summary>
        public bool Undelete(string name, string to = null)
        {
            Flush();
            Binned one = InBin(name, true, out List<string> like);
            if (one == null)
            {
                if (like.Count > 1) AskWhich("more than one deleted world is called something like that: " + Quoted(like) + ". Say which one to bring back", "bring back from the deleted ones", like);
                else _world.Note(_bin.Count == 0 ? "nothing deleted is kept" : "no deleted world is called \"" + name + "\"");
                return false;
            }
            if (All(true).Count >= MaxSaves)
            {
                _world.Note("\"" + one.Name + "\" stays with the deleted ones: that is " + MaxSaves + " saved worlds, the most there is room for");
                return false;
            }
            string called = Key(to).Length > 0 ? to : one.Name;
            if (Find(called, false, out string taken) != null)
            {
                AskWhich("there is a save called \"" + taken + "\" now. Say what to call the one that comes back, as in \"bring back the deleted " + one.Name + " as old " + one.Name + "\"",
                    "bring back, and what to call the deleted one, as its name is taken", new List<string> { one.Name });
                return false;
            }
            string path = FreePath(Key(called));
            bool back = Guard("undelete", () =>
            {
                bool renamed = called != one.Name;
                if (renamed) Rewrite(one.Path, called);
                try { Carry(one.Path, path); }
                catch (Exception)
                {
                    if (renamed) Guard("undelete", () => Rewrite(one.Path, one.Name));
                    throw;
                }
            });
            LookInBin();
            Look();
            Refresh();
            _world.Note(back ? "\"" + called + "\" is among your saved worlds again" : "could not bring back \"" + one.Name + "\": it is still with the deleted ones");
            return back;
        }

        /// <summary>Does away with a deleted save, or with all of them ("all"). There is no way back from this, so nothing near the name will do, and nothing that has not been deleted first.</summary>
        public bool Purge(string name)
        {
            Flush();
            Binned one = InBin(name, false, out List<string> like);
            string key = Key(name);
            var gone = new List<Binned>();
            if (one != null) gone.Add(one);
            else if (key == "all" || key == "everything") gone.AddRange(_bin);
            if (gone.Count == 0)
            {
                _world.Note(key.Length == 0 ? "say which deleted world to do away with" : _bin.Count == 0 ? "nothing deleted is kept"
                    : "no deleted world is called \"" + name + "\"" + (like.Count > 0 ? ". Say its whole name: " + Quoted(like) : Find(name, false, out _) != null ? ". It is still saved: delete it first" : ""));
                return false;
            }
            int left = 0;
            foreach (Binned each in gone) if (!Guard("purge", () => Erase(each.Path))) left++;
            LookInBin();
            Refresh();
            string what = one != null ? "\"" + one.Name + "\"" : "everything deleted";
            _world.Note(left > 0 ? "could not do away with " + what : what + " is gone for good" + (one != null && InBin(name, false, out _) != null ? ". There is another deleted one of that name" : ""));
            return left == 0;
        }
    }
}
