using System;
using System.IO;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Whose things the app has about it: where the address and token of the server are read from, and saved worlds,
    /// preferences, photos and logs are kept. It is the player's own, or one that a test, a picture run or a regression run made
    /// for itself and may throw away. Everything asks here (`ImagineApp.Data`), and nothing else asks the system.
    ///
    /// One that may be thrown away is chosen before the app exists. In it there is no server but one that is named to it.
    /// </summary>
    public static class Profile
    {
        /// <summary>What a run leaves in the folder it made, with its own name in it. A folder without that is not a run's to clear.</summary>
        public const string Marker = ".imaginevr-run";

        /// <summary>Where nobody listens: the address of a profile that has been given none.</summary>
        public const string NoServer = "http://127.0.0.1:1";

        static string _personal;

        /// <summary>
        /// The player's own, which the system gives to each app apart: by its identifier on a headset, by its maker's and its own name
        /// on a computer. So a beta, which has others (see Builder.As), starts with nothing and finds nothing of the app beside it.
        /// A test puts a stand-in here.
        /// </summary>
        public static string Personal { get => _personal ?? Application.persistentDataPath; set => _personal = value; }

        /// <summary>It was made to be thrown away, and is nobody's.</summary>
        public static bool Disposable => ImagineApp.DataFolder != null;

        /// <summary>A folder in `root` for this run alone, empty and marked as its own. What an earlier run of that name left there is cleared away, and nothing else is.</summary>
        public static string Make(string root, string run)
        {
            Clear(root, run);
            string folder = In(root, run);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, Marker), run + "\n");
            return folder;
        }

        /// <summary>
        /// Clears away what the run of that name made in `root`. Refuses, and touches nothing, for a name that leads anywhere but into
        /// `root`, for a folder that is a link, and for one that this run has not marked. A link within it goes, and what it led to stays.
        /// (`scripts/snapshots.py clear` goes by the same rules.)
        /// </summary>
        public static void Clear(string root, string run)
        {
            string folder = In(root, run);
            if (Link(root)) throw Refused(root, "it is a link to somewhere else");
            if (Link(folder)) throw Refused(folder, "it is a link to somewhere else");
            if (File.Exists(folder)) throw Refused(folder, "it is a file");
            if (!Directory.Exists(folder)) return;
            string marker = Path.Combine(folder, Marker);
            if (Link(marker) || !File.Exists(marker) || File.ReadAllText(marker).Trim() != run) throw Refused(folder, "no run called " + run + " has marked it as its own");
            Empty(folder, marker);
            File.Delete(marker);        // last, so that a clearing that was cut short can be gone on with
            Directory.Delete(folder);
        }

        static string In(string root, string run)
        {
            if (string.IsNullOrWhiteSpace(root)) throw Refused(root, "it is no folder");
            if (string.IsNullOrWhiteSpace(run) || run != run.Trim() || run.Trim('.').Length == 0 || run.IndexOfAny(new[] { '/', '\\', ':' }) >= 0) throw Refused(run, "it is not the name of a run");
            string folder = Path.GetFullPath(Path.Combine(root, run));
            if (Path.GetDirectoryName(folder) != Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)) throw Refused(folder, "it is not in " + root);
            return folder;
        }

        static void Empty(string folder, string but)
        {
            foreach (string each in Directory.GetFileSystemEntries(folder))
            {
                if (each == but) continue;
                if (!Link(each) && Directory.Exists(each)) { Empty(each, but); Directory.Delete(each); }
                else Unlink(each);
            }
        }

        /// <summary>The thing itself is a link, whatever it leads to, if to anything.</summary>
        static bool Link(string path)
        {
            try { return (File.GetAttributes(path.TrimEnd(Path.DirectorySeparatorChar)) & FileAttributes.ReparsePoint) != 0; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        static void Unlink(string path)
        {
            if (Link(path) && Directory.Exists(path)) Directory.Delete(path, false);     // the link, which is how one to a folder goes
            else File.Delete(path);
        }

        static InvalidOperationException Refused(string what, string why) => new InvalidOperationException("refusing to clear \"" + what + "\": " + why);
    }
}
