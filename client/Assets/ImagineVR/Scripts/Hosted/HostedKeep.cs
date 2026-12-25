using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>A Mac that this headset may come back to without a code. `Secret` is what lets it in: it is shown to nobody and written nowhere but here.</summary>
    public sealed class KnownMac
    {
        /// <summary>The hash of its certificate: this and nothing else says that it is the same Mac.</summary>
        public byte[] Host;
        public string Alias, Address, Device, Secret;
        public int Port;
    }

    /// <summary>
    /// What the headset remembers of the Macs it plays with, in a folder that belongs to the app alone: docs/hosted-play.md, "Remembering and
    /// forgetting". Not in the folder of the saves, which anyone with a cable can read, and not in imagine.json. No code is ever in it.
    /// </summary>
    public sealed class HostedKeep
    {
        const int Most = 8;

        readonly string _file, _build;
        volatile KnownMac[] _macs = new KnownMac[0];

        /// <summary>The four letters by which a Mac's screen tells this headset from another. They are made once.</summary>
        public string Label { get; private set; }
        /// <summary>The way of talking that worked here with this build, if the first did not, and why it did not.</summary>
        public CarrierKind Carrier { get; private set; }
        public string CarrierWhy { get; private set; }
        /// <summary>"Check my words first" (#185): they see everything that was heard before it is built.</summary>
        public bool ChecksWords { get; private set; }

        /// <summary>The one that was last played with first. It is another list whenever it changes, and one thread only changes it.</summary>
        public IReadOnlyList<KnownMac> Macs => _macs;

        /// <summary>`folder` null: there is nowhere that is private, so nothing is kept from one day to the next. `build`: this app's, as another may talk in another way.</summary>
        public HostedKeep(string folder, string build)
        {
            _build = build;
            _file = folder != null ? Path.Combine(folder, "macs.json") : null;
            Dictionary<string, object> said = null;
            try { if (_file != null && File.Exists(_file)) said = MiniJson.ParseObject(File.ReadAllText(_file)); }
            catch (Exception) { /* it can't be read: then nobody is known */ }
            Label = said.Text("label");
            var macs = new List<KnownMac>();
            foreach (Dictionary<string, object> each in said.Each("macs"))
            {
                var mac = new KnownMac { Host = Crypto.OfHex(each.Text("host"), 32), Alias = each.Text("alias"), Address = each.Text("address"), Port = (int)(each.Number("port") ?? 0.0), Device = each.Text("device"), Secret = each.Text("secret") };
                if (mac.Host != null && mac.Alias != null && mac.Device != null && mac.Secret != null && mac.Port > 0 && mac.Port < 65536) macs.Add(mac);
            }
            _macs = macs.ToArray();
            ChecksWords = said.Get("check_words") is true;
            if (said.Text("carrier") == "spare" && said.Text("build") == build)
            {
                Carrier = CarrierKind.Spare;
                CarrierWhy = said.Text("why");
            }
            if (HeadsetSelf.Labelled(Label)) return;
            Label = HeadsetSelf.NewLabel();
            Write();
        }

        /// <summary>
        /// That of this device. On a headset it is the app's folder that nothing backs up and no cable reads (`Context.getNoBackupFilesDir()`), and if
        /// the system won't name it there is none. Asked on the main thread.
        /// </summary>
        public static string Folder()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Profile.Disposable)
            {
                try
                {
                    using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                    using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                    using (var folder = activity.Call<AndroidJavaObject>("getNoBackupFilesDir"))
                        return Path.Combine(folder.Call<string>("getAbsolutePath"), "hosted");
                }
                catch (Exception e)
                {
                    SessionLog.Write("hosted", "what", "no_private_folder", "type", e.GetType().Name);
                    return null;
                }
            }
#endif
            return Path.Combine(ImagineApp.Data, "hosted");
        }

        /// <summary>From now on it is known. False: that could not be written, and it holds only until the app is closed.</summary>
        public bool Keep(KnownMac mac)
        {
            _macs = new[] { mac }.Concat(_macs.Where(each => !Crypto.Same(each.Host, mac.Host) && each.Alias != mac.Alias)).Take(Most).ToArray();
            return Write();
        }

        public bool Forget(byte[] host)
        {
            KnownMac[] left = _macs.Where(each => !Crypto.Same(each.Host, host)).ToArray();
            if (left.Length == _macs.Length) return true;
            _macs = left;
            return Write();
        }

        public void Talks(CarrierKind by, string why)
        {
            if (Carrier == by && CarrierWhy == why) return;
            Carrier = by;
            CarrierWhy = why;
            Write();
        }

        public void Checks(bool on)
        {
            if (ChecksWords == on) return;
            ChecksWords = on;
            Write();
        }

        bool Write()
        {
            if (_file == null) return false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file));
                string temporary = _file + ".new";
                File.WriteAllText(temporary, MiniJson.Serialize(new Dictionary<string, object>
                {
                    ["label"] = Label, ["carrier"] = Carrier == CarrierKind.Spare ? "spare" : "websocket", ["why"] = CarrierWhy, ["build"] = _build, ["check_words"] = ChecksWords,
                    ["macs"] = _macs.Select(each => new Dictionary<string, object>
                    {
                        ["host"] = Crypto.Hex(each.Host), ["alias"] = each.Alias, ["address"] = each.Address, ["port"] = each.Port, ["device"] = each.Device, ["secret"] = each.Secret
                    }).ToList()
                }), new UTF8Encoding(false));
                if (File.Exists(_file)) File.Replace(temporary, _file, null);
                else File.Move(temporary, _file);
                return true;
            }
            catch (Exception e)
            {
                SessionLog.Write("hosted", "what", "not_kept", "type", e.GetType().Name);
                return false;
            }
        }
    }
}
