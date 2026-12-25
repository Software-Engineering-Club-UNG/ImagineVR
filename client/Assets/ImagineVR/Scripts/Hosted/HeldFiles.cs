using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ImagineVR
{
    /// <summary>
    /// What a killed process leaves (#323): docs/hosted-play.md, "If a process ends without closing". While a game runs, all that its writer is told is in two files beside
    /// its trace; closed, it removes them. The service has the same in held.py, and shared/hosted-trace.json ("held") holds both to it.
    ///
    /// It is told on whichever thread writes a line; `Flush` and `Remove` are for the thread that has the disk.
    /// </summary>
    public sealed class HeldFiles
    {
        const double Rotates = 60000;
        const int MostOfOne = 1000000;

        readonly string _folder, _stem;
        readonly List<(string File, bool Empties, string Text)> _coming = new List<(string, bool, string)>();       // which file, whether it is emptied first, what is added
        readonly HashSet<string> _made = new HashSet<string>();
        long _h, _size;
        string _file = "a";
        double? _first;

        public HeldFiles(string folder, string game, string role, string process) { (_folder, _stem) = (folder, "held-" + game + "-" + role + "-" + process + "-"); }

        string At(string file) => Path.Combine(_folder, _stem + file + ".ndjson");

        /// <param name="json">The line, without `sequence` and `event_id`.</param>
        public void Told(double at, string json)
        {
            bool empties = _first is double first && (at - first >= Rotates || _size >= MostOfOne);
            if (empties) (_file, _first, _size) = (_file == "a" ? "b" : "a", null, 0);
            _first ??= at;
            Adds("\"line\":" + json, empties);
        }

        /// <summary>What was told before is counted in a `health` line that is made just now.</summary>
        public void Summed() => Adds("\"summed\":true");

        /// <summary>The app is put away and may never be woken.</summary>
        public void Away() => Adds("\"away\":true");

        void Adds(string what, bool empties = false)
        {
            string text = "{\"h\":" + ++_h + "," + what + "}\n";
            _size += text.Length;
            lock (_coming) _coming.Add((_file, empties, text));
        }

        /// <summary>What there is to add is added. With nothing to add the current file is still touched, so that it is seen to be alive. A failure costs these and no more.</summary>
        public void Flush()
        {
            (string File, bool Empties, string Text)[] coming;
            lock (_coming)
            {
                coming = _coming.ToArray();
                _coming.Clear();
            }
            try
            {
                for (int i = 0; i < coming.Length;)
                {
                    // one call to the system for each file, not for each line
                    (string file, bool empties, _) = coming[i];
                    var whole = new StringBuilder();
                    do whole.Append(coming[i++].Text); while (i < coming.Length && coming[i].File == file && !coming[i].Empties);
                    Directory.CreateDirectory(_folder);
                    using (var open = new FileStream(At(file), empties ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(whole.ToString());
                        open.Write(bytes, 0, bytes.Length);
                    }
                    _made.Add(file);
                }
                if (coming.Length == 0 && _made.Contains(_file)) File.SetLastWriteTimeUtc(At(_file), DateTime.UtcNow);
            }
            catch (Exception) { /* it costs these, and never the game or the trace */ }
        }

        public void Remove()
        {
            lock (_coming) _coming.Clear();
            foreach (string file in new[] { "a", "b" })
                try { File.Delete(At(file)); }
                catch (Exception) { /* whoever makes room for a new game takes it */ }
        }
    }
}
