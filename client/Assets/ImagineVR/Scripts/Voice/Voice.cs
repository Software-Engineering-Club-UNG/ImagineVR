using System;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Push-to-talk. While the talk button is held the microphone records; on release the
    /// recording is sent as one request. A press shorter than 0.4 seconds is ignored.
    /// </summary>
    public sealed class Voice : MonoBehaviour
    {
        public Rig Rig;
        public Terminal Terminal;
        /// <summary>Something that was asked for is still being built.</summary>
        public Func<bool> Busy;
        /// <summary>Takes what was said: 16 kHz, mono.</summary>
        public Action<byte[]> Send;

        public const int SampleRate = 16000;
        const int MaxSeconds = 30;
        const float MinSeconds = 0.4f;

        IEar _ear;
        bool _recording;
        float _startedAt;
        TerminalState _stateBefore;
        readonly float[] _meter = new float[512];
        bool _warned;
        float _peak;   // loudest level heard in this recording: 0 means the microphone gave silence

        /// <summary>They are speaking just now.</summary>
        public bool Recording => _recording;

        void Start() { if (!Ear.Here.Allowed) Ear.Here.Ask(); }

        void Update()
        {
            if (Rig == null) return;
            if (Rig.TalkPressed && !_recording) Begin();
            if (_recording)
            {
                Terminal.SetMic(Level());
                if (Rig.TalkReleased || !Rig.TalkHeld || Time.time - _startedAt > MaxSeconds - 0.5f) End();
            }
        }

        void Begin()
        {
            _peak = 0f;
            _ear = Ear.Here;
            if (!_ear.There)
            {
                SessionLog.Write("voice", "what", "no microphone");
                if (!_warned)
                {
                    _warned = true;
                    Terminal.Note("no microphone found. Allow microphone access, or type a request instead.");
                }
                return;
            }
            if (!_ear.Open(MaxSeconds)) return;
            _recording = true;
            _startedAt = Time.time;
            SessionLog.Write("voice", "what", "listening", "microphone", _ear.Name);
            _stateBefore = Terminal.State == TerminalState.Listening ? TerminalState.Ready : Terminal.State;
            Terminal.SetState(TerminalState.Listening);
            Terminal.SetHint("release to send");
            Sfx.Play("listen_on", Terminal.transform.position, 0.5f);
            Rig.Haptic(true, 0.4f, 0.04f);
        }

        void End()
        {
            _recording = false;
            float seconds = Time.time - _startedAt;
            int position = _ear.At, channels = _ear.Channels, rate = _ear.Rate;
            float[] samples = seconds < MinSeconds || position <= 0 ? null : new float[Mathf.Min(position, _ear.Room) * channels];
            if (samples != null) _ear.Read(samples, 0);
            _ear.Close();
            Terminal.SetMic(0f);
            Terminal.SetHint(HintText());
            Sfx.Play("listen_off", Terminal.transform.position, 0.45f);

            if (samples == null)
            {
                SessionLog.Write("voice", "what", "dropped", "seconds", seconds, "samples", position,
                    "why", seconds < MinSeconds ? "too short" : "nothing recorded");
                // (what was being built when they began to speak may have finished since, or been stopped)
                Terminal.SetState(_stateBefore == TerminalState.Problem || !Busy() ? TerminalState.Ready : _stateBefore);
                return;
            }
            SessionLog.Write("voice", "what", "sent", "seconds", seconds, "samples", position, "rate", rate, "loudest", _peak);
            // the server takes 16 kHz mono only; some microphones ignore the rate they were asked for
            byte[] wav = EncodeWav(ToMono16k(samples, channels, rate), 1, SampleRate);
            Terminal.SetState(TerminalState.Thinking);   // acknowledge straight away
            Send(wav);
        }

        /// <summary>Stops listening and throws the recording away.</summary>
        public void Cancel()
        {
            if (!_recording) return;
            _recording = false;
            _ear.Close();
            Terminal.SetMic(0f);
            Terminal.SetHint(HintText());
            SessionLog.Write("voice", "what", "cancelled");
        }

        /// <summary>Something to say next, shown beside the hint. The app keeps it fresh (see ImagineApp.NextIdea).</summary>
        public string Idea;

        public string HintText()
        {
            bool xr = Rig != null && Rig.XrActive;
            string how = "hold " + Controls.Talk.Name(xr) + " to speak" + (xr ? "" : ", or type");
            // the hint row is narrow, and the bubble by the hand already says how to talk
            return string.IsNullOrEmpty(Idea) ? how : "try \"" + Idea + "\"";
        }

        /// <summary>Loudness of the last few milliseconds, 0..1, for the terminal's meter.</summary>
        float Level()
        {
            int start = _ear.At - _meter.Length;
            if (start < 0) return 0f;
            _ear.Read(_meter, start);
            float level = Level(Rms(_meter, 0, _meter.Length));
            _peak = Mathf.Max(_peak, level);
            return level;
        }

        public static float Rms(float[] samples, int from, int count)
        {
            float sum = 0f;
            for (int i = from; i < from + count; i++) sum += samples[i] * samples[i];
            return Mathf.Sqrt(sum / count);
        }

        /// <summary>How far a meter goes, 0..1, at that loudness.</summary>
        public static float Level(float rms) => Mathf.Clamp01(rms * 9f);

        /// <summary>Mixes down to mono and, if the microphone recorded at another rate, resamples to 16 kHz.</summary>
        public static float[] ToMono16k(float[] samples, int channels, int rate)
        {
            channels = Mathf.Max(1, channels);
            int frames = samples.Length / channels;
            var mono = new float[frames];
            for (int f = 0; f < frames; f++)
            {
                float v = 0f;
                for (int c = 0; c < channels; c++) v += samples[f * channels + c];
                mono[f] = v / channels;
            }
            if (rate == SampleRate || rate <= 0 || frames < 2) return mono;
            int outFrames = Mathf.Max(1, (int)((long)frames * SampleRate / rate));
            var resampled = new float[outFrames];
            float step = (float)rate / SampleRate;
            // average the input each output sample covers when slowing down, so high notes do not fold over
            int span = Mathf.Max(1, Mathf.RoundToInt(step));
            for (int i = 0; i < outFrames; i++)
            {
                float at = i * step;
                int a = Mathf.Min((int)at, frames - 1);
                if (span <= 1)
                {
                    int b = Mathf.Min(a + 1, frames - 1);
                    resampled[i] = Mathf.Lerp(mono[a], mono[b], at - a);
                }
                else
                {
                    float sum = 0f;
                    int n = 0;
                    for (int k = a; k < a + span && k < frames; k++, n++) sum += mono[k];
                    resampled[i] = sum / Mathf.Max(1, n);
                }
            }
            return resampled;
        }

        /// <summary>16-bit PCM WAV, mixed down to mono.</summary>
        public static byte[] EncodeWav(float[] samples, int channels, int rate)
        {
            int frames = samples.Length / Mathf.Max(1, channels);
            int dataBytes = frames * 2;
            var wav = new byte[44 + dataBytes];
            void Ascii(int offset, string text) { for (int i = 0; i < text.Length; i++) wav[offset + i] = (byte)text[i]; }
            void Int32(int offset, int value) { Buffer.BlockCopy(BitConverter.GetBytes(value), 0, wav, offset, 4); }
            void Int16(int offset, short value) { Buffer.BlockCopy(BitConverter.GetBytes(value), 0, wav, offset, 2); }
            Ascii(0, "RIFF"); Int32(4, 36 + dataBytes); Ascii(8, "WAVE");
            Ascii(12, "fmt "); Int32(16, 16); Int16(20, 1); Int16(22, 1); Int32(24, rate); Int32(28, rate * 2); Int16(32, 2); Int16(34, 16);
            Ascii(36, "data"); Int32(40, dataBytes);
            for (int f = 0; f < frames; f++)
            {
                float v = 0f;
                for (int c = 0; c < channels; c++) v += samples[f * channels + c];
                v = Mathf.Clamp(v / channels, -1f, 1f);
                short s = (short)(v * 32767f);
                wav[44 + f * 2] = (byte)(s & 0xFF);
                wav[45 + f * 2] = (byte)((s >> 8) & 0xFF);
            }
            return wav;
        }
    }
}
