using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// One world on its way to the disk. What goes into it is fixed when it is asked for. How it went is
    /// known once the file has been written out and put in the old one's place, and is acted on in the
    /// main thread after that: until it is `Settled`, nothing may be said of it.
    /// </summary>
    public sealed class SaveWrite
    {
        /// <summary>The name of the save; for the headset's own copies, of the place it is a copy of.</summary>
        public string Name { get; internal set; }
        /// <summary>Asked for by the user, and not one of the copies the headset keeps for itself.</summary>
        public bool Named { get; internal set; }
        public bool Settled { get; internal set; }
        /// <summary>Why it was not kept, or null. The file there was before is then as it was.</summary>
        public Exception Error { get; internal set; }
        public bool Kept => Settled && Error == null;
        /// <summary>How many of its lines did not fit into the file; more than none only for a recovery copy, which says so itself.</summary>
        public int Omitted { get; internal set; }

        internal string Path;
        internal bool Hurt;         // a fault kept some of what has happened there out of it
        internal int Place;         // which place it is of: see Saves._place
        internal Task Work;
    }

    /// <summary>
    /// The writing of files, off the main thread and one after the other. Only a file that is whole and
    /// in its place is a save: the name, the list and what the user is told follow from that, and a write
    /// that fails leaves all of them, and the file there was, as they were.
    ///
    /// One file holds so many statements and so many bytes. A place that is more than that is never
    /// written over a whole one, not by name and not by itself: the user is told, and what fits of it
    /// goes into a recovery copy beside the headset's own whole one, marked as a part of a place.
    /// </summary>
    public sealed partial class Saves
    {
        /// <summary>A write is over, whichever way it went (see SaveWrite.Error). Raised in the main thread, after everything here has acted on it.</summary>
        public event Action<SaveWrite> Written;
        /// <summary>Called with each step of a write ("create", "write", "flush", "replace") and its file, before it, on the thread that writes. Tests hold a write back here, or make it fail.</summary>
        public Action<string, string> Step;

        readonly Queue<SaveWrite> _writes = new Queue<SaveWrite>();     // not settled yet, oldest first
        Task _writing = Task.CompletedTask;
        readonly List<KeyValuePair<string, string>> _saved = new List<KeyValuePair<string, string>>();     // the saves there are: path and name
        int _place;             // goes up whenever this stops being the place it was, by a load or by starting over
        string _wanted;         // the name last asked for here that nothing has been kept under yet: "save it" means that one
        bool _closing, _toldOfCopies, _toldTooBig;

        /// <summary>A place put into words, as it is at that moment.</summary>
        sealed class Words
        {
            public string Name, Saved;
            public List<string> Lines, State;
            public bool Hurt;
            /// <summary>Why one file does not hold all of it, for the user; null when it does.</summary>
            public string TooBig;
            /// <summary>The same for two copies between which nothing worth keeping has happened: see Saves.Progress.cs.</summary>
            public ulong Mark;
            /// <summary>Where the user was, which the mark says nothing of.</summary>
            public Vector3 At;
            /// <summary>And what the clocks said that go on by themselves.</summary>
            public ulong Clocks;
        }

        Words InWords(string name)
        {
            List<Dictionary<string, object>> state = Lines(out bool hurt);
            return InWords(name, Ledger, state, hurt);
        }

        /// <summary>On any thread, as long as nobody changes the ledger meanwhile (see Ledger.Copy).</summary>
        static Words InWords(string name, Ledger ledger, List<Dictionary<string, object>> state, bool hurt)
        {
            var words = new Words { Name = name, Saved = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), Lines = ledger.Lines(), State = new List<string>(state.Count), Hurt = hurt };
            foreach (Dictionary<string, object> line in state) words.State.Add(MiniJson.Serialize(line));
            words.Mark = MarkOf(words.Lines, state, out words.At, out words.Clocks);
            int size = Size(Header(words, words.Lines.Count + words.State.Count, 0));
            foreach (string line in words.Lines) size += Size(line);
            foreach (string line in words.State) size += Size(line);
            if (words.Lines.Count > Ledger.MaxEntries) words.TooBig = "it has " + words.Lines.Count + " parts, and a save holds " + Ledger.MaxEntries;
            else if (size > MaxBytes) words.TooBig = "it comes to " + (size + 1023) / 1024 + " KB, and a save holds " + MaxBytes / 1024;
            return words;
        }

        static int Size(string line) => Utf8.GetByteCount(line) + 1;

        static string Header(Words words, int count, int omitted)
        {
            var header = new Dictionary<string, object>
            {
                ["imagine_save"] = Version, ["name"] = words.Name, ["saved"] = words.Saved, ["count"] = count,
            };
            if (omitted > 0) { header["partial"] = true; header["omitted"] = omitted; }
            return MiniJson.Serialize(header);
        }

        /// <summary>
        /// The headset's own copy of the place (`_auto`, `_last`). A place too big for one file does not go
        /// over the last whole copy: what fits of it goes beside that, and is there only while it is the newer. So is what
        /// had only been begun.
        /// </summary>
        SaveWrite Keep(string file, Words words) =>
            words.TooBig == null ? Write(PathOf(file), words, false, PathOf(file + Part), PathOf(file + Begun)) : Write(PathOf(file + Part), words, false, PathOf(file + Begun));

        /// <summary>
        /// The words are what the world is now; the file is written on another thread, one write after
        /// the other, beside the old file and then put in its place, so there is always a whole one.
        /// Once it is there, `outdated` goes.
        /// </summary>
        SaveWrite Write(string path, Words words, bool named, params string[] outdated)
        {
            string folder = _folder;
            var write = new SaveWrite { Name = words.Name, Named = named, Path = path, Place = _place, Hurt = words.Hurt };
            write.Work = _writing = _writing.ContinueWith(_ =>
            {
                try
                {
                    List<string> lines = words.Lines, state = words.State;
                    if (words.TooBig != null)
                    {
                        int all = lines.Count + state.Count;
                        // (the words themselves stay as they are: they may have to be written again)
                        write.Omitted = Fit(lines = new List<string>(lines), state = new List<string>(state), MaxBytes - Size(Header(words, all, all)));
                    }
                    var text = new StringBuilder();
                    text.Append(Header(words, lines.Count + state.Count, write.Omitted)).Append('\n');
                    foreach (string line in lines) text.Append(line).Append('\n');
                    foreach (string line in state) text.Append(line).Append('\n');
                    if (named) WriteOver(folder, path, Utf8.GetBytes(text.ToString()), Step);
                    else Put(folder, path, Utf8.GetBytes(text.ToString()));
                    foreach (string old in outdated) Guard("outdated", () => Erase(old));
                }
                catch (Exception e) { write.Error = e; }
            }, TaskScheduler.Default);
            _writes.Enqueue(write);
            return write;
        }

        /// <summary>
        /// Cuts a place that is too big down to one file, leaving out what matters least: the noises and
        /// the weather, then the latest changes; then as much of what happened since it was built as there
        /// is still room for, from the start of its list. Returns how many lines went.
        /// </summary>
        static int Fit(List<string> lines, List<string> state, int room)
        {
            int all = lines.Count + state.Count, size = 0;
            foreach (string line in lines) size += Size(line);
            for (int rank = 0; rank <= 3 && (size > room || lines.Count > Ledger.MaxEntries); rank++)
                for (int i = lines.Count - 1; i >= 0 && (size > room || lines.Count > Ledger.MaxEntries); i--)
                {
                    if (Worth(lines[i]) != rank) continue;
                    size -= Size(lines[i]);
                    lines.RemoveAt(i);
                }
            var kept = new List<string>(state.Count);
            foreach (string line in state)
            {
                int n = Size(line);
                if (size + n > room) continue;
                size += n;
                kept.Add(line);
            }
            state.Clear();
            state.AddRange(kept);
            return all - lines.Count - state.Count;
        }

        /// <summary>Writes a file beside the old one and puts it in its place. The old one becomes the one before it, or if `instead` is gone.</summary>
        void Put(string folder, string path, byte[] bytes, bool instead = false) => WriteBytesAtomic(folder, path, bytes, Step, !instead);

        /// <summary>Shared atomic write used by both solo saves and hosted saves. Leaves the existing file intact on any failure.</summary>
        internal static void WriteBytesAtomic(string folder, string path, byte[] bytes, Action<string, string> step = null, bool keepBefore = true)
        {
            string temporary = path + ".tmp";
            try
            {
                step?.Invoke("create", path);
                Directory.CreateDirectory(folder);
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write))
                {
                    step?.Invoke("write", path);
                    stream.Write(bytes, 0, bytes.Length);
                    step?.Invoke("flush", path);
                    stream.Flush(true);
                }
                step?.Invoke("replace", path);
                if (!keepBefore) InsteadFile(temporary, path); else MoveFile(temporary, path);
            }
            catch (Exception)
            {
                // half a file is no use to anyone, and on a full disk it is in the way
                try { File.Delete(temporary); } catch (Exception) { }
                throw;
            }
        }

        internal static bool IsDiskFull(Exception e)
        {
            for (Exception each = e; each != null; each = each.InnerException)
            {
                int code = each.HResult & 0xFFFF;
                if (code == 28 || code == 69 || code == 0x27 || code == 0x70) return true; // ENOSPC, EDQUOT, Windows disk-full
                string msg = each.Message ?? "";
                if (msg.IndexOf("No space", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("Disk full", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("quota", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        internal static int FitLines(List<string> lines, List<string> state, int room) => Fit(lines, state, room);

        internal static string SaveHeader(string name, DateTime savedUtc, int count, int omitted = 0) =>
            Header(new Words { Name = name, Saved = savedUtc.ToString("o", CultureInfo.InvariantCulture) }, count, omitted);

        /// <summary>Acts on the writes that are over. Never waits for one that is not.</summary>
        void Conclude()
        {
            while (_writes.Count > 0 && _writes.Peek().Work.IsCompleted)
            {
                SaveWrite write = _writes.Dequeue();
                write.Settled = true;
                if (write.Error == null) Done(write); else Failed(write);
                Written?.Invoke(write);
            }
        }

        void Done(SaveWrite write)
        {
            if (!write.Named) { _toldOfCopies = false; Refresh(); return; }
            int at = _saved.FindIndex(save => save.Key == write.Path);
            var saved = new KeyValuePair<string, string>(write.Path, write.Name);
            if (at < 0) _saved.Add(saved); else _saved[at] = saved;
            Refresh();
            // the place it is of may have been left while it was being written
            if (write.Place == _place)
            {
                Current = write.Name;
                if (Key(_wanted) == Key(write.Name)) _wanted = null;
            }
            Tell("saved as \"" + write.Name + "\"" + (write.Hurt ? ", but not all of what has happened here since it was built" : ""));
        }

        void Failed(SaveWrite write)
        {
            SessionLog.Write("saves", "what", "write", "file", Path.GetFileName(write.Path), "error", write.Error.GetType().Name, "message", write.Error.Message);
            if (write.Place == _place) _dirty = true;       // it is tried again at the next turn's end, or before that
            _owed |= write == _keeping;
            if (write.Named)
                Tell("could not save \"" + write.Name + "\": the headset would not write the file. " +
                    (There(write.Path) ? "What was saved under that name before is still there" : "Nothing is kept under that name yet") +
                    ". Ask again to try once more");
            else if (!_toldOfCopies && write.Place == _place && !Loading)
            {
                _toldOfCopies = true;       // once, and not after every turn of a full disk
                Tell("could not keep this place by itself: the headset would not write the file. It is tried again every little while; until it works, a restart loses what is new here");
            }
        }

        /// <summary>This stops being the place it was.</summary>
        void Left(string name)
        {
            _place++;
            Current = name;
            _wanted = _refused = null;
            _toldTooBig = false;
        }

        void Tell(string text) { if (!_closing && _world != null) _world.Note(text); }

        /// <summary>
        /// Waits for everything being written, and acts on it. Only for when the app is about to stop, or
        /// a file has to be there: anything else follows `Written`.
        /// </summary>
        public void Flush()
        {
            _writing.Wait();
            Conclude();
        }
    }
}
