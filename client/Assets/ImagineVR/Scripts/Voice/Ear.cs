using UnityEngine;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

namespace ImagineVR
{
    /// <summary>A microphone, for whoever listens: push-to-talk (Voice) and the trial of it (SoundCheck), one of them at a time.</summary>
    public interface IEar
    {
        /// <summary>This device has one.</summary>
        bool There { get; }
        /// <summary>The wearer lets this app listen.</summary>
        bool Allowed { get; }
        /// <summary>Has the headset ask them whether it may.</summary>
        void Ask();
        string Name { get; }
        /// <summary>Listens from now on, for so many seconds; or `round`, until it is closed, and then it keeps the last so many. False: it can't.</summary>
        bool Open(int seconds, bool round = false);
        /// <summary>What it records, which may be something else than it was asked for.</summary>
        int Rate { get; }
        int Channels { get; }
        /// <summary>For how many samples there is room, and the place of the next one; of each channel.</summary>
        int Room { get; }
        int At { get; }
        /// <summary>What was recorded from that place on, as much as there is room for in `into`.</summary>
        void Read(float[] into, int from);
        /// <summary>Lets go of the microphone, and nothing that was recorded is there any more.</summary>
        void Close();
    }

    public static class Ear
    {
        /// <summary>That of this device. (Only a test sets another one, and gives it what it hears.)</summary>
        public static IEar Here { get; set; } = new DeviceEar();
    }

    sealed class DeviceEar : IEar
    {
        AudioClip _clip;

        public bool There => Microphone.devices != null && Microphone.devices.Length > 0;
        public string Name { get; private set; }
        public int Rate => _clip.frequency;
        public int Channels => _clip.channels;
        public int Room => _clip.samples;
        public int At => Microphone.GetPosition(Name);

#if UNITY_ANDROID
        public bool Allowed => Permission.HasUserAuthorizedPermission(Permission.Microphone);
        public void Ask() { Permission.RequestUserPermission(Permission.Microphone); }
#else
        public bool Allowed => true;
        public void Ask() { }
#endif

        public bool Open(int seconds, bool round)
        {
            Close();
            if (!There) return false;
            Name = Microphone.devices[0];
            _clip = Microphone.Start(Name, round, seconds, Voice.SampleRate);
            return _clip != null;
        }

        public void Read(float[] into, int from) { _clip.GetData(into, from); }

        public void Close()
        {
            if (_clip == null) return;
            Microphone.End(Name);
            Object.Destroy(_clip);
            _clip = null;
        }
    }
}
