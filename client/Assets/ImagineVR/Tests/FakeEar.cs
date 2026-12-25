using System;
using UnityEngine;

namespace ImagineVR.Tests
{
    /// <summary>A microphone that hears what a test gives it and nothing else, and counts what is done with it. No test has the real one (OwnProfile).</summary>
    public sealed class FakeEar : IEar
    {
        public bool There { get; set; } = true;
        public bool Allowed { get; set; } = true;
        public string Name => "a test";
        public int Rate { get; set; } = 16000;
        public int Channels { get; set; } = 1;
        public int Room { get; private set; }
        public int At => _round ? _came % Room : Math.Min(_came, Room);
        public int Asked, Opened;
        public bool IsOpen => _room != null;

        float[] _room;
        bool _round;
        int _came;

        public void Ask() { Asked++; }

        public bool Open(int seconds, bool round)
        {
            if (IsOpen) throw new InvalidOperationException("two listen at once");
            Opened++;
            Room = Rate * seconds;
            _room = new float[Room * Channels];
            (_round, _came) = (round, 0);
            return true;
        }

        public void Read(float[] into, int from) { for (int i = 0; i < into.Length; i++) into[i] = _room[(from * Channels + i) % _room.Length]; }

        public void Close() { _room = null; }

        /// <summary>So many seconds more, as loud as `sound` says for each second of it.</summary>
        public void Hears(float seconds, Func<float, float> sound)
        {
            if (!IsOpen) return;
            for (int i = 0, n = Mathf.RoundToInt(seconds * Rate); i < n; i++, _came++)
                for (int c = 0; c < Channels; c++) _room[(_came % Room) * Channels + c] = Mathf.Clamp(sound((float)i / Rate), -1f, 1f);
        }

        public static float Nothing(float t) => 0.0004f * Mathf.Sin(t * 377f);
        /// <summary>Somebody who speaks: a voice, and a pause after each word.</summary>
        public static Func<float, float> Speech(float loud = 0.25f) => t => t % 0.5f < 0.35f ? loud * Mathf.Sin(t * 2f * Mathf.PI * 180f) : Nothing(t);
    }
}
