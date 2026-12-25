using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImagineVR
{
    /// <summary>
    /// Trying the microphone before anything is asked for (#186). It shows how loud somebody is heard, keeps three seconds of them, says whether that was any good, and
    /// plays it back when it is told to. All of it is in memory: nothing goes to a disk or to anybody, and once it is closed nothing is left. Nobody else may listen meanwhile.
    /// </summary>
    public sealed class SoundCheck
    {
        public enum Step
        {
            Closed,
            /// <summary>Until there is a microphone that it may listen to. It looks again by itself.</summary>
            Waits,
            Listens,
            /// <summary>It has its three seconds, and the microphone is let go.</summary>
            Has,
            Plays
        }

        public enum Found { Nothing, NoMicrophone, NotAllowed, Silence, TooLoud, Good }

        // It hears in pieces of a twentieth of a second, and keeps sixty.
        const int PerSecond = 20, Kept = 3 * PerSecond, RoomSeconds = 10;
        /// <summary>So many are kept from before the first sound, since no word begins at its loudest.</summary>
        const int Before = 3;
        /// <summary>So many have to have a sound in them. With fewer it was a knock, or a button.</summary>
        const int Enough = 6;
        /// <summary>From here on it is a sound (RMS). A quiet room is far below, and a low voice just above. Not measured on a Quest yet.</summary>
        public const float Faint = 0.008f;
        /// <summary>Beyond this a microphone can't go. A piece is broken when a fiftieth of it is there, and the sample when a quarter of a second is: a single bang does no harm.</summary>
        const float Limit = 0.985f;
        const int Broken = PerSecond / 4;
        const float Patience = 4f;      // seconds without a sound, until it says so

        readonly AudioSource _speaker;
        IEar _ear;
        AudioClip _clip;
        float[] _piece, _ring, _sample;
        readonly bool[] _loud = new bool[Kept], _broken = new bool[Kept];
        int _rate, _next, _heard;
        float _wait, _quiet, _level;

        public Step Now { get; private set; }
        public Found Finds { get; private set; }
        /// <summary>Somebody is speaking.</summary>
        public bool Hears { get; private set; }
        /// <summary>0..1, of what is heard or played just now. It rises at once and sinks slowly.</summary>
        public float Level { get; private set; }

        public SoundCheck(GameObject on)
        {
            _speaker = on.AddComponent<AudioSource>();
            _speaker.playOnAwake = false;
        }

        /// <summary>Begins, or begins anew. `ask`: the wearer may be asked for the microphone, which nobody wants to be more than once.</summary>
        public void Open(bool ask)
        {
            Close();
            _ear = Ear.Here;
            if (ask && !_ear.Allowed) _ear.Ask();
            Begins();
        }

        void Begins()
        {
            _wait = 1f;
            Now = Step.Waits;
            Finds = !_ear.Allowed ? Found.NotAllowed : !_ear.There || !_ear.Open(RoomSeconds, true) ? Found.NoMicrophone : Found.Nothing;
            if (Finds != Found.Nothing) return;
            Now = Step.Listens;
            _rate = _ear.Rate;
            _piece = new float[_rate / PerSecond * _ear.Channels];
            _ring = new float[_rate / PerSecond * Kept];
            _next = _heard = 0;
            _quiet = 0f;
        }

        public void Tick(float dt)
        {
            if (Now == Step.Waits && (_wait -= dt) <= 0f) Begins();
            else if (Now == Step.Listens) Listens(dt);
            else if (Now == Step.Plays)
            {
                if (_speaker.isPlaying) _level = Voice.Level(Voice.Rms(_sample, Mathf.Min(_speaker.timeSamples, _sample.Length - _rate / PerSecond), _rate / PerSecond));
                else Stop();
            }
            Level = Mathf.Max(_level, Mathf.MoveTowards(Level, _level, 2.5f * dt));
        }

        void Listens(float dt)
        {
            _quiet += dt;
            int frames = _rate / PerSecond, came = _ear.At - _next;
            if (came < 0) came += _ear.Room;
            for (; came >= frames && Now == Step.Listens; came -= frames)
            {
                _ear.Read(_piece, _next);
                _next = (_next + frames) % _ear.Room;
                Takes(frames);
            }
            if (Now != Step.Listens) return;
            if (_quiet > Patience) Finds = Found.Silence;
            else if (Hears) Finds = Found.Nothing;
        }

        void Takes(int frames)
        {
            int slot = _heard++ % Kept, channels = _piece.Length / frames, most = 0;
            for (int f = 0; f < frames; f++)
            {
                float v = 0f;
                for (int c = 0; c < channels; c++) v += _piece[f * channels + c];
                _ring[slot * frames + f] = v /= channels;
                if (Mathf.Abs(v) >= Limit) most++;
            }
            float loudness = Voice.Rms(_ring, slot * frames, frames);
            _level = Voice.Level(loudness);
            _loud[slot] = loudness >= Faint;
            _broken[slot] = most * 50 >= frames;
            if (_loud[slot]) _quiet = 0f;

            int held = Mathf.Min(_heard, Kept), first = -1, loud = 0, broken = 0;
            for (int i = _heard - held; i < _heard; i++)
            {
                if (_broken[i % Kept]) broken++;
                if (!_loud[i % Kept]) continue;
                loud++;
                if (first < 0) first = i;
            }
            Hears = loud > 1;
            if (loud < Enough || _heard - first < Kept - Before) return;
            _sample = new float[held * frames];
            for (int i = 0; i < held; i++) Array.Copy(_ring, (_heard - held + i) % Kept * frames, _sample, i * frames, frames);
            LetsGo();
            Finds = broken >= Broken ? Found.TooLoud : Found.Good;
            Now = Step.Has;
        }

        public void Play()
        {
            if (Now != Step.Has) return;
            _clip = AudioClip.Create("Microphone test", _sample.Length, 1, _rate, false);
            _clip.SetData(_sample, 0);
            _speaker.clip = _clip;
            _speaker.Play();
            Now = Step.Plays;
        }

        public void Stop()
        {
            if (Now != Step.Plays) return;
            Now = Step.Has;
            _level = 0f;
            _speaker.Stop();
            _speaker.clip = null;
            Object.Destroy(_clip);
        }

        /// <summary>The same as push-to-talk would send it, or null.</summary>
        public byte[] Wav() => _sample == null ? null : Voice.EncodeWav(Voice.ToMono16k(_sample, 1, _rate), 1, Voice.SampleRate);

        /// <summary>It is over: nobody listens, nothing is played, and what was heard is gone.</summary>
        public void Close()
        {
            Stop();
            if (Now == Step.Listens) LetsGo();
            _sample = null;
            Level = 0f;
            Finds = Found.Nothing;
            Now = Step.Closed;
        }

        void LetsGo()
        {
            _ear.Close();
            _ring = _piece = null;
            _level = 0f;
            Hears = false;
        }

        /// <summary>What to tell them, in a headset or at a computer: a few words to be read at a glance, and what to do.</summary>
        public (string Big, string Small) Words(bool xr) => Now == Step.Plays ? ("This is how you sound", "") : Finds switch
        {
            Found.NoMicrophone => ("No microphone", "None was found. Is another app using it?"),
            Found.NotAllowed => ("Not allowed to listen", "Allow ImagineVR the microphone in the headset's Settings, under Privacy and safety."),
            Found.Silence => ("I hear nothing", xr ? "Is the microphone muted? Look in the headset's Settings, under Audio." : "Is the microphone muted, or not allowed? Look in the System Settings, under Sound and under Privacy."),
            Found.TooLoud => ("Too loud", "The words break up. Speak a little more softly."),
            Found.Good => ("That was good", "The microphone hears you well."),
            _ => (Hears ? "I can hear you" : "Say something", "It listens for three seconds, and nothing leaves this " + (xr ? "headset." : "computer."))
        };
    }
}
