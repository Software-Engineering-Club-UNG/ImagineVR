using System;
using System.Collections.Generic;
using System.IO;

namespace ImagineVR
{
    /// <summary>
    /// What was chosen on the host's settings screen, in a file of its own (`host.json`) in the folder that Profile gives. There
    /// is none until something has been changed. What a later version keeps in it is left as it is.
    /// </summary>
    public sealed class HostSettings
    {
        readonly string _path;
        Dictionary<string, object> _all = new Dictionary<string, object>();

        public HostSettings(string path)
        {
            _path = path;
            try { if (File.Exists(path)) _all = MiniJson.ParseObject(File.ReadAllText(path)) ?? _all; }
            catch (Exception) { /* one that can't be read is as good as none, and is written anew when something is chosen */ }
            Look();
        }

        /// <summary>The opening isn't shown when the app starts.</summary>
        public bool SkipOpening { get => On("skip_opening"); set => _all["skip_opening"] = value; }

        /// <summary>Less motion, whatever the Mac says.</summary>
        public bool ReduceMotion { get => On("reduce_motion"); set => _all["reduce_motion"] = value; }

        /// <summary>The Mac asks every app for less motion (System Settings, Accessibility). It is asked again by Look.</summary>
        public bool MacReducesMotion { get; private set; }

        /// <summary>Nothing moves by itself.</summary>
        public bool Still => ReduceMotion || MacReducesMotion;

        /// <summary>How the Mac is asked. (Only a test puts another here.)</summary>
        public static Func<bool> Mac = MacSystem.ReducesMotion;

        public void Look() { MacReducesMotion = Mac(); }

        bool On(string name) => _all.TryGetValue(name, out object v) && v is true;

        /// <summary>False if it couldn't be: then it holds until the app is closed.</summary>
        public bool Keep()
        {
            string temporary = _path + ".new";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                File.WriteAllText(temporary, MiniJson.Serialize(_all));
                if (File.Exists(_path)) File.Replace(temporary, _path, null);
                else File.Move(temporary, _path);
                return true;
            }
            catch (Exception)
            {
                try { File.Delete(temporary); } catch (Exception) { }
                return false;
            }
        }
    }
}
