using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The reading of files, and what is done so that there is always a whole one to read. A save is two
    /// files, the newest and the one before it (`.bak`), and a place is worth more whole and a little older
    /// than new and in pieces. So a damaged file is never what is loaded while a whole one is there, and
    /// never takes a whole one's place behind the next that is written.
    ///
    /// A file that says itself that it is a part of a place (see Saves.Write.cs) is not damaged: it is
    /// whole when all that it says it holds is there.
    /// </summary>
    public sealed partial class Saves
    {
        const string Before = ".bak";

        /// <summary>What there is in one file.</summary>
        sealed class Reading
        {
            /// <summary>The save it is of, whichever of its two files this is.</summary>
            public string Path;
            public readonly List<Statement> Statements = new List<Statement>();
            /// <summary>How many of them build the place. With none there is nothing to load.</summary>
            public int Place;
            /// <summary>Not everything that was written is there.</summary>
            public bool Hurt = true;
            /// <summary>How much it says was left out of it, as the place was too big for one file.</summary>
            public int Omitted;
            /// <summary>There was a newer one, and that one is damaged.</summary>
            public bool Older;
            public DateTime? Saved;
            public bool Sound => Place > 0 && !Hurt;
        }

        /// <summary>
        /// The statements in one file. Lines that do not parse, or that are not part of a place, are passed
        /// over. On any thread.
        /// </summary>
        static Reading ReadFile(string path, bool before = false)
        {
            var reading = new Reading { Path = path, Older = before };
            string file = before ? path + Before : path;
            Guard("read", () =>
            {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > MaxBytes * 2) return;
                string[] lines = File.ReadAllText(file, Utf8).Split('\n');
                int expected = -1, read = 0;
                bool hurt = false;
                for (int i = 0; i < lines.Length && reading.Place < Ledger.MaxEntries * 2; i++)
                {
                    if (lines[i].Trim().Length == 0) continue;
                    var fields = MiniJson.ParseObject(lines[i].Trim());
                    if (fields != null && fields.ContainsKey("imagine_save"))
                    {
                        Statement header = Statement.Wrap(fields);
                        expected = header.Int("count", -1);
                        if (header.Flag("partial")) reading.Omitted = Mathf.Max(1, header.Int("omitted", 1));
                        if (DateTime.TryParse(header.Str("saved"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime saved)) reading.Saved = saved;
                        continue;
                    }
                    if (!Statement.TryParse(lines[i], out Statement s)) { hurt = true; continue; }
                    read++;
                    if (Ledger.Keeps(s.Op)) reading.Place++; else if (s.Op != StateOp) continue;   // a newer version's statements are skipped
                    reading.Statements.Add(s);
                }
                reading.Hurt = hurt || expected < 0 || read < expected;
            });
            return reading;
        }

        /// <summary>A save, from the newest file if that is whole, else from the one before it if that is; failing both, from the one there is more left of.</summary>
        static Reading Read(string path)
        {
            Reading newest = ReadFile(path);
            if (newest.Sound || !File.Exists(path + Before)) return newest;
            Reading before = ReadFile(path, true);
            return before.Sound || before.Place > newest.Place ? before : newest;
        }

        /// <summary>
        /// Where they were before a restart or a load; failing that, the place as last written down. Null when there
        /// is neither. A part that is kept beside a whole one is the newer of the two, but not if it is damaged.
        /// </summary>
        Reading ReadLast(bool whole)
        {
            foreach (string file in new[] { LastFile, AutoFile })
            {
                Reading best = null;
                foreach (string path in whole ? new[] { PathOf(file) } : new[] { PathOf(file + Part), PathOf(file) })
                {
                    if (!There(path)) continue;
                    Reading reading = Read(path);
                    if (best != null) reading.Older = true;
                    if (reading.Sound) return reading;
                    if (best == null || reading.Place > best.Place) best = reading;
                }
                if (best != null) return best;
            }
            return !whole && AnyBegun ? Read(PathOf(LastFile + Begun)) : null;
        }

        /// <summary>Is a place kept, all of it, that they were in before?</summary>
        bool AnyWhole => There(PathOf(LastFile)) || There(PathOf(AutoFile));

        /// <summary>Is there anything to go back to that is not a save by name?</summary>
        bool AnyLast(bool whole) => AnyWhole || !whole && (There(PathOf(LastFile + Part)) || There(PathOf(AutoFile + Part)) || AnyBegun);

        /// <summary>Was something being built when the app was last left, that never came to its end?</summary>
        bool AnyBegun => There(PathOf(LastFile + Begun));

        /// <summary>What the user is told of a save that is not what was last written, or not all of it; null when it is.</summary>
        static string Amiss(Reading reading, string label)
        {
            string when = reading.Saved.HasValue ? " from " + reading.Saved.Value.ToLocalTime().ToString("d MMMM, HH:mm", CultureInfo.InvariantCulture) : "";
            if (reading.Sound) return reading.Older ? "the newest copy of " + label + " is damaged: bringing back the one before it" + when + ", which is whole" : null;
            return "part of that save was damaged: bringing back the rest" + (reading.Older ? " of the copy" + when : "");
        }

        // ------------------------------------------------------------------ one file in the place of another

        /// <summary>The files written here that are known to be whole: how long each was and when it was written, for as long as nobody else touches it. Used only by whoever is writing.</summary>
        readonly Dictionary<string, KeyValuePair<long, DateTime>> _whole = new Dictionary<string, KeyValuePair<long, DateTime>>();

        static KeyValuePair<long, DateTime> Stamp(string path)
        {
            var info = new FileInfo(path);
            return new KeyValuePair<long, DateTime>(info.Length, info.LastWriteTimeUtc);
        }

        bool IsWhole(string path) =>
            File.Exists(path) && (_whole.TryGetValue(path, out KeyValuePair<long, DateTime> known) && known.Equals(Stamp(path)) || ReadFile(path).Sound);

        internal static bool TryReadSave(string path, out List<Statement> statements, out bool hurt, out int omitted, out DateTime? saved)
        {
            Reading reading = Read(path);
            statements = reading.Statements;
            hurt = reading.Hurt;
            omitted = reading.Omitted;
            saved = reading.Saved;
            return reading.Place > 0;
        }

        /// <summary>
        /// One file over another, and from here on known to be whole. The old one is kept as the one before it, unless it is damaged and there
        /// is a whole one there already: that one is worth keeping, and the damaged one is not.
        /// </summary>
        void Move(string from, string to)
        {
            MoveFile(from, to, path => IsWhole(path));
            _whole[to] = Stamp(to);
        }

        static void MoveFile(string from, string to, Func<string, bool> isWhole = null)
        {
            if (File.Exists(to))
            {
                bool intact = isWhole != null ? isWhole(to) : ReadFile(to).Sound;
                if (File.Exists(to + Before) && !intact && ReadFile(to, true).Sound) File.Delete(to);
                else
                {
                    try { File.Replace(from, to, to + Before); return; }
                    catch (Exception e) when (e is IOException || e is PlatformNotSupportedException)
                    {
                        File.Copy(to, to + Before, true);
                        File.Delete(to);
                    }
                }
            }
            File.Move(from, to);
        }

        void Instead(string from, string to)
        {
            _whole.Remove(to);
            InsteadFile(from, to);
        }

        static void InsteadFile(string from, string to)
        {
            try { File.Replace(from, to, null); }
            catch (Exception e) when (e is IOException || e is PlatformNotSupportedException)
            {
                File.Delete(to);
                File.Move(from, to);
            }
        }

        /// <summary>
        /// What was autosaved before this start becomes where they were last time, so that building something new does
        /// not write over it. True when there is a whole copy of it.
        /// </summary>
        bool SetAside(string from, string to)
        {
            if (IsWhole(from))
            {
                Move(from, to);
                File.Delete(from + Before);     // of the same place, and older: it must not be taken for the one before what is written next
                return true;
            }
            Reading before = ReadFile(from, true);
            if (before.Sound && !File.Exists(from))
            {
                // the newest is not there at all. It may have been set aside already, and this be what was left behind
                Reading last = ReadFile(to);
                if (last.Sound && !(before.Saved > last.Saved)) { File.Delete(from + Before); return false; }
            }
            if (before.Sound)
            {
                // both as they are, the whole one first: there is one at every moment of this
                Erase(to);
                File.Move(from + Before, to + Before);
                if (File.Exists(from)) File.Move(from, to);
                return true;
            }
            if (!File.Exists(from)) return false;
            Move(from, to);         // only pieces, but the newest there are; a whole one stays behind them
            _whole.Remove(to);
            return false;
        }
    }
}
