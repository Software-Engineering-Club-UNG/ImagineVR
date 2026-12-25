using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The voices of the Mac's world in a headset (docs/hosted-play.md, "What no wearer asked for"): the headset asks for one when it hears the line, and gets it from the
    /// Mac by whichever way the two are connected.
    /// </summary>
    public sealed class HostedVoices
    {
        const int AtOnce = 3;           // each is a connection of its own, and the Mac's door has room for a few

        static string Folder => Path.Combine(Profile.Disposable ? ImagineApp.Data : Application.temporaryCachePath, "voices");

        readonly MacLink _link;
        int _going;

        HostedVoices(MacLink link) { _link = link; }

        public static void Of(Lines lines, MacLink link)
        {
            var it = new HostedVoices(link);
            lines.Asks = it.Asks;
            lines.Gets = it.Gets;
            try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); }       // of an app that was closed while somebody spoke
            catch (Exception) { }
        }

        IEnumerator Asks(string text, string voice, Action<string> says)
        {
            while (_going >= AtOnce) yield return null;
            _going++;
            bool told = false;
            string where = null;
            _link.Voice(text, voice, url => (told, where) = (true, url));
            for (float until = Time.unscaledTime + 15f; !told && Time.unscaledTime < until;) yield return null;
            _going--;
            says(where);
        }

        IEnumerator Gets(string url, int seconds, Func<bool> wanted, Action<AudioClip> got)
        {
            while (_going >= AtOnce && wanted()) yield return null;
            if (!wanted()) yield break;
            _going++;
            bool came = false;
            byte[] sound = null;
            _link.Sound(url, data => (came, sound) = (true, data));
            for (float until = Time.unscaledTime + seconds; !came && Time.unscaledTime < until;) yield return null;
            _going--;
            if (!wanted()) yield break;
            string file = sound != null ? Keep(sound, url.EndsWith(".wav") ? ".wav" : ".mp3") : null;
            if (file == null) { got(null); yield break; }
            // (Unity makes a sound out of what is in a file or at an address, and out of nothing else)
            AudioClip clip = null;
            yield return Lines.Fetch(new Uri(file).AbsoluteUri, seconds, () => true, made => clip = made);
            try { File.Delete(file); }
            catch (Exception) { }
            if (wanted()) got(clip);
            else if (clip != null) UnityEngine.Object.Destroy(clip);
        }

        static string Keep(byte[] sound, string kind)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string file = Path.Combine(Folder, Guid.NewGuid().ToString("N") + kind);
                File.WriteAllBytes(file, sound);
                return file;
            }
            catch (Exception e)
            {
                SessionLog.Write("hosted", "what", "voice_not_kept", "type", e.GetType().Name);
                return null;
            }
        }
    }
}
