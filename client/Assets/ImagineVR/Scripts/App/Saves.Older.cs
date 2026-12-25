using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ImagineVR
{
    /// <summary>
    /// What a named save was before it was written over, kept in a folder of its own. A version belongs to the file of its save, so that
    /// it goes along under another name. Only saves by name have them: the copies the headset makes by itself, of its own place every
    /// little while and of a Mac's world, are written over as ever and push nothing out.
    /// </summary>
    public sealed partial class Saves
    {
        /// <summary>As many of one world. A few evenings' worth of "save it" over the same one, and few enough to be chosen from on the panel.</summary>
        public const int MaxOlder = 5;
        /// <summary>
        /// And so much for all of them. One that comes from a Mac may be 4 MB, so thirty worlds with five each could come to 600 MB of a
        /// headset that has its games on it too; most are far below 100 KB and never come near this.
        /// </summary>
        public const int MaxOlderBytes = 24 * 1024 * 1024;
        const string OlderFolder = "older";
        const char Numbered = '~';
        public static long OlderRoom = MaxOlderBytes;      // (MaxOlderBytes; a test has less, and need not write that much)

        public sealed class Older
        {
            public string Path;
            public DateTime? Saved;
            internal int Number;        // goes up with each, whatever the headset takes the date to be
        }

        /// <summary>The versions there are of the save in this file, the latest first.</summary>
        public static List<Older> OlderOf(string path)
        {
            var all = new List<Older>();
            Guard("older", () =>
            {
                string folder = System.IO.Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder = System.IO.Path.Combine(folder, OlderFolder))) return;
                foreach (string file in Directory.GetFiles(folder, System.IO.Path.GetFileNameWithoutExtension(path) + Numbered + "*"))
                {
                    if (NumberOf(file) is int number) all.Add(new Older { Path = file, Number = number, Saved = SavedIn(file) });
                }
                all.Sort((a, b) => b.Number.CompareTo(a.Number));
            });
            return all;
        }

        static int? NumberOf(string file)
        {
            if (!file.EndsWith(Extension, StringComparison.Ordinal)) return null;
            string stem = System.IO.Path.GetFileNameWithoutExtension(file);
            return int.TryParse(stem.Substring(stem.LastIndexOf(Numbered) + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : (int?)null;
        }

        /// <summary>
        /// Writes a named save, over whatever is there. That is put among the older ones first, and if either cannot be written both
        /// are as they were: the oldest go only once the new one is in its place.
        /// </summary>
        internal static void WriteOver(string folder, string path, byte[] bytes, Action<string, string> step)
        {
            string kept = KeepOlder(path, bytes, step);
            try { WriteBytesAtomic(folder, path, bytes, step); }
            catch (Exception)
            {
                // (unless the old one is gone from its place: then this is what is left of it)
                if (kept != null && There(path)) Guard("older", () => File.Delete(kept));
                throw;
            }
            if (kept != null) Guard("older", () => Prune(path));
        }

        /// <summary>The file it was put in; null if nothing had to be.</summary>
        static string KeepOlder(string path, byte[] next, Action<string, string> step)
        {
            if (!There(path)) return null;
            Reading read = Read(path);      // what a load would bring back, which is the one before if the newest is damaged
            if (read.Place == 0) return null;
            string before = File.ReadAllText(read.Older ? path + Before : path, Utf8);
            // saved again with nothing changed, or cut off after this the last time: there is nothing to keep that is not kept
            if (Body(before) == Body(Utf8.GetString(next))) return null;
            List<Older> older = OlderOf(path);
            if (older.Count > 0 && Body(File.ReadAllText(older[0].Path, Utf8)) == Body(before)) return null;
            string folder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path), OlderFolder);
            int number = older.Count > 0 ? older[0].Number + 1 : 1;
            string file = System.IO.Path.Combine(folder, System.IO.Path.GetFileNameWithoutExtension(path) + Numbered + number.ToString(CultureInfo.InvariantCulture) + Extension);
            WriteBytesAtomic(folder, file, Utf8.GetBytes(before), step);
            return file;
        }

        /// <summary>All but the first line, which says when.</summary>
        static string Body(string text) => text.Substring(text.IndexOf('\n') + 1);

        static void Prune(string path)
        {
            foreach (Older old in OlderOf(path).Skip(MaxOlder)) File.Delete(old.Path);
            string folder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path), OlderFolder);
            if (!Directory.Exists(folder)) return;
            var all = Directory.GetFiles(folder).Where(file => NumberOf(file) != null)
                .Select(file => (File: file, Size: new FileInfo(file).Length, Saved: SavedIn(file) ?? DateTime.MinValue))
                .OrderBy(each => each.Saved).ThenBy(each => NumberOf(each.File)).ToList();
            long size = all.Sum(each => each.Size);
            for (int i = 0; i < all.Count && size > OlderRoom; size -= all[i++].Size) File.Delete(all[i].File);
        }

        static void DropOlder(string path)
        {
            foreach (Older old in OlderOf(path)) Guard("older", () => File.Delete(old.Path));
        }

        /// <summary>
        /// Makes a save of its own out of a version, so that the newest stays as it is and what is done next goes somewhere new. Its
        /// name, or null and `why` for the user.
        /// </summary>
        public static string CopyOlder(string version, string name, out string why)
        {
            why = null;
            string folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(version));
            List<(string Path, string Name)> all = ListSaved(folder);
            if (all.Count >= MaxSaves)
            {
                why = "There are " + MaxSaves + " saved worlds, the most there is room for. Delete one first, playing alone.";
                return null;
            }
            // (no longer than a name that is spoken is taken to be: "load it" has to find it)
            string stem = (name.Length > 32 ? name.Substring(0, 32).Trim() : name) + " copy", copy = stem;
            for (int n = 2; all.Exists(save => Key(save.Name) == Key(copy)); n++) copy = stem + " " + n;
            string made = null;
            Guard("copy", () =>
            {
                string text = File.ReadAllText(version, Utf8);
                int end = text.IndexOf('\n');
                Dictionary<string, object> header = end > 0 ? MiniJson.ParseObject(text.Substring(0, end)) : null;
                if (header == null || !header.ContainsKey("imagine_save") || Read(version).Place == 0) return;
                header["name"] = copy;
                header["saved"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                WriteBytesAtomic(folder, FreePathForHosted(folder, copy), Utf8.GetBytes(MiniJson.Serialize(header) + text.Substring(end)));
                made = copy;
            });
            if (made == null) why = "That version could not be copied. The headset may be out of storage space.";
            return made;
        }
    }
}
