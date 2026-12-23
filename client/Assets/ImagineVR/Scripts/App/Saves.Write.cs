using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;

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

        internal string Path;
        internal int Place;         // which place it is of: see Saves._place
        internal Task Work;
    }

    /// <summary>
    /// The writing of files, off the main thread and one after the other. Only a file that is whole and
    /// in its place is a save: the name, the list and what the user is told follow from that, and a write
    /// that fails leaves all of them, and the file there was, as they were.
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
        bool _closing, _toldOfCopies;

        /// <summary>
        /// The words are put together now, from the world as it is; the file is written on another
        /// thread, one write after the other, beside the old file and then put in its place, so there
        /// is always a whole one.
        /// </summary>
        SaveWrite Write(string path, string name, bool named)
        {
            List<string> lines = Ledger.Lines();
            List<string> state = State();
            var header = new Dictionary<string, object>
            {
                ["imagine_save"] = Version, ["name"] = name, ["saved"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            };
            Fit(lines, state, MaxBytes - 256);
            header["count"] = lines.Count + state.Count;
            var text = new StringBuilder();
            text.Append(MiniJson.Serialize(header)).Append('\n');
            foreach (string line in lines) text.Append(line).Append('\n');
            foreach (string line in state) text.Append(line).Append('\n');
            byte[] bytes = Utf8.GetBytes(text.ToString());
            string folder = _folder;
            var write = new SaveWrite { Name = name, Named = named, Path = path, Place = _place };
            write.Work = _writing = _writing.ContinueWith(_ =>
            {
                try { Put(folder, path, bytes); }
                catch (Exception e) { write.Error = e; }
            }, TaskScheduler.Default);
            _writes.Enqueue(write);
            return write;
        }

        void Put(string folder, string path, byte[] bytes)
        {
            string temporary = path + ".tmp";
            try
            {
                Step?.Invoke("create", path);
                Directory.CreateDirectory(folder);
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write))
                {
                    Step?.Invoke("write", path);
                    stream.Write(bytes, 0, bytes.Length);
                    Step?.Invoke("flush", path);
                    stream.Flush(true);
                }
                Step?.Invoke("replace", path);
                Move(temporary, path);
            }
            catch (Exception)
            {
                // half a file is no use to anyone, and on a full disk it is in the way
                try { File.Delete(temporary); } catch (Exception) { }
                throw;
            }
        }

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
            if (!write.Named) { _toldOfCopies = false; return; }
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
            Tell("saved as \"" + write.Name + "\"");
        }

        void Failed(SaveWrite write)
        {
            SessionLog.Write("saves", "what", "write", "file", Path.GetFileName(write.Path), "error", write.Error.GetType().Name, "message", write.Error.Message);
            if (write.Place == _place) _dirty = true;       // the next turn's end tries again
            if (write.Named)
                Tell("could not save \"" + write.Name + "\": the headset would not write the file. " +
                    (File.Exists(write.Path) || File.Exists(write.Path + ".bak") ? "What was saved under that name before is still there" : "Nothing is kept under that name yet") +
                    ". Ask again to try once more");
            else if (!_toldOfCopies && write.Place == _place && write.Path == PathOf(AutoFile))
            {
                _toldOfCopies = true;       // once, and not after every turn of a full disk
                Tell("could not keep this place by itself: the headset would not write the file. It is tried again after every turn; until it works, a restart loses what is new here");
            }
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
