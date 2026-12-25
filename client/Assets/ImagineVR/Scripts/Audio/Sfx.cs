using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Short sound effects, synthesised at startup so the project needs no audio files.
    /// A clip placed at Resources/Sfx/&lt;name&gt; replaces the synthesised one.
    /// </summary>
    public static class Sfx
    {
        const int Rate = 24000;
        static readonly Dictionary<string, AudioClip> Clips = new Dictionary<string, AudioClip>();
        static AudioSource[] _pool;
        static int _next;
        static Transform _root;

        public static void Init(Transform parent)
        {
            if (_root != null) return;
            var go = new GameObject("Sfx");
            go.transform.SetParent(parent, false);
            _root = go.transform;
            _pool = new AudioSource[10];
            for (int i = 0; i < _pool.Length; i++)
            {
                var child = new GameObject("Voice" + i);
                child.transform.SetParent(_root, false);
                AudioSource src = child.AddComponent<AudioSource>();
                src.playOnAwake = false;
                src.spatialBlend = 1f;
                src.rolloffMode = AudioRolloffMode.Linear;
                src.minDistance = 1f;
                src.maxDistance = 40f;
                src.dopplerLevel = 0f;
                _pool[i] = src;
            }
        }

        public static void Play(string name, Vector3 position, float volume = 1f, float pitch = 1f)
        {
            if (World.Instance != null && World.Instance.Quiet) return;
            Creature.Heard(Known(name), position);
            if (World.Instance != null) World.Instance.Tell("sound", position, "name", name, "volume", volume, "pitch", pitch);
            if (_root == null) return;
            AudioClip clip = Get(name);
            if (clip == null) return;
            AudioSource src = _pool[_next];
            _next = (_next + 1) % _pool.Length;
            src.transform.position = position;
            src.clip = clip;
            src.volume = Mathf.Clamp01(volume);
            src.pitch = Mathf.Clamp(pitch, 0.3f, 3f);
            src.Play();
        }

        /// <summary>
        /// What a sound asked for by another name comes out as. The model writes the word for what
        /// it hears in its head ("gunshot", "laser", "explosion"), and silence is the worst answer.
        /// </summary>
        static string Known(string name)
        {
            switch ((name ?? "").ToLowerInvariant().Replace(' ', '_').Replace('-', '_'))
            {
                case "shot": case "bang": case "gun": case "rifle": case "pistol": case "fire": case "gunfire": case "shoot": case "bullet": return "gunshot";
                case "laser": case "blaster": case "ray": case "pew": case "beam": return "zap";
                case "explosion": case "explode": case "blast": case "cannon": case "shotgun": case "bomb": return "boom";
                case "hit": case "impact": case "punch": case "knock": return "thud";
                case "magic": case "twinkle": case "shimmer": return "sparkle";
                case "swing": case "swoosh": case "wind": return "whoosh";
                case "ding": case "ring": return "bell";
                case "click": return "tap";
                case "cheer": case "party": return "confetti";
                default: return name;
            }
        }

        /// <summary>A sound made on the spot (`sfx`), found by name like any other from now on.</summary>
        public static void Register(string name, AudioClip clip) { if (!string.IsNullOrEmpty(name) && clip != null) Clips[name] = clip; }

        public static AudioClip Get(string name)
        {
            name = Known(name);
            if (Clips.TryGetValue(name, out AudioClip clip)) return clip;
            // the sounds the third version names, synthesised from a recipe the first time they are wanted
            clip = Synth.Builtin(name);
            if (clip != null) { Clips[name] = clip; return clip; }
            clip = Resources.Load<AudioClip>("Sfx/" + name);
            if (clip == null)
            {
                float[] data = Synthesise(name);
                if (data != null)
                {
                    clip = AudioClip.Create(name, data.Length, 1, Rate, false);
                    clip.SetData(data, 0);
                }
            }
            Clips[name] = clip;
            return clip;
        }

        // ------------------------------------------------------------------ synthesis

        static float[] Buffer(float seconds) => new float[Mathf.CeilToInt(seconds * Rate)];

        static void Tone(float[] buf, float start, float length, float f0, float f1, float volume, float decay = 4f, float attack = 0.004f)
        {
            int s0 = Mathf.Clamp((int)(start * Rate), 0, buf.Length), n = Mathf.Min((int)(length * Rate), buf.Length - s0);
            double phase = 0;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)Rate, u = i / (float)n;
                float f = Mathf.Lerp(f0, f1, u);
                phase += 2.0 * Math.PI * f / Rate;
                float env = Mathf.Min(1f, t / attack) * Mathf.Exp(-decay * u) * (1f - u * u * u);
                buf[s0 + i] += (float)Math.Sin(phase) * env * volume;
            }
        }

        /// <summary>A buzz through a bill: the overtones near two pitches are the loud ones.</summary>
        static void Nasal(float[] buf, float length, float f0, float f1, float attack, float volume)
        {
            int n = Mathf.Min((int)(length * Rate), buf.Length);
            double phase = 0;
            for (int i = 0; i < n; i++)
            {
                float u = i / (float)n, f = Mathf.Lerp(f0, f1, u * u), x = 0f;
                phase += 2.0 * Math.PI * f / Rate;
                float open = Mathf.Lerp(1250f, 950f, u);
                for (int k = 1; k <= 14; k++)
                {
                    float a = (k * f - open) / 380f, b = (k * f - 2300f) / 450f;
                    x += (float)Math.Sin(phase * k + k * 0.6f) * (0.1f + 0.5f * Mathf.Exp(-a * a) + 0.2f * Mathf.Exp(-b * b));
                }
                float env = Mathf.SmoothStep(0f, 1f, i / (float)Rate / attack) * Mathf.SmoothStep(0f, 1f, (1f - u) / 0.45f);
                buf[i] += x * env * volume;
            }
        }

        /// <summary>A tone that swells and dies away with a wobble in its pitch, as a throat makes.</summary>
        static void Voice(float[] buf, float start, float length, float f0, float f1, float volume, float wobbleHz, float wobble, float attack)
        {
            int s0 = Mathf.Clamp((int)(start * Rate), 0, buf.Length), n = Mathf.Min((int)(length * Rate), buf.Length - s0);
            double phase = 0;
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)Rate, u = i / (float)n;
                float f = Mathf.Lerp(f0, f1, u) * (1f + wobble * Mathf.Sin(2f * Mathf.PI * wobbleHz * t) * u);
                phase += 2.0 * Math.PI * f / Rate;
                float env = Mathf.Min(1f, t / attack) * (1f - u * u);
                // a little of the octave above gives it a rasp
                buf[s0 + i] += ((float)Math.Sin(phase) + 0.35f * (float)Math.Sin(phase * 2.0 + 0.5)) * env * volume;
            }
        }

        /// <summary>A sound that plays round and round on its own source: an engine, the wind of speed.</summary>
        public static AudioSource Loop(string name, Transform parent, float spatial)
        {
            var go = new GameObject("Loop_" + name);
            go.transform.SetParent(parent, false);
            AudioSource src = go.AddComponent<AudioSource>();
            src.clip = Get(name);
            src.loop = true;
            src.playOnAwake = false;
            src.spatialBlend = spatial;
            src.dopplerLevel = 0f;
            src.volume = 0f;
            return src;
        }

        static void Noise(float[] buf, float start, float length, float volume, float decay, float lowpass, int seed)
        {
            var rng = new System.Random(seed);
            int s0 = Mathf.Clamp((int)(start * Rate), 0, buf.Length), n = Mathf.Min((int)(length * Rate), buf.Length - s0);
            float y = 0f;
            for (int i = 0; i < n; i++)
            {
                float u = i / (float)n;
                float x = (float)rng.NextDouble() * 2f - 1f;
                y += (x - y) * lowpass;
                buf[s0 + i] += y * Mathf.Exp(-decay * u) * (1f - u) * volume;
            }
        }

        static float[] Synthesise(string name)
        {
            float[] b;
            switch (name)
            {
                case "blip":      // a tool call landing
                    b = Buffer(0.12f); Tone(b, 0, 0.12f, 880, 880, 0.22f, 7); Tone(b, 0, 0.1f, 1760, 1760, 0.06f, 9); return b;
                case "tick":      // a character being typed
                    b = Buffer(0.03f); Noise(b, 0, 0.03f, 0.12f, 6, 0.6f, 3); return b;
                case "listen_on":
                    b = Buffer(0.22f); Tone(b, 0, 0.1f, 520, 520, 0.2f, 5); Tone(b, 0.09f, 0.13f, 780, 780, 0.2f, 5); return b;
                case "listen_off":
                    b = Buffer(0.22f); Tone(b, 0, 0.1f, 780, 780, 0.18f, 5); Tone(b, 0.09f, 0.13f, 520, 520, 0.18f, 5); return b;
                case "done":      // a turn finishing
                    b = Buffer(0.9f); Tone(b, 0, 0.6f, 523.25f, 523.25f, 0.14f, 4); Tone(b, 0.08f, 0.6f, 659.25f, 659.25f, 0.12f, 4);
                    Tone(b, 0.16f, 0.7f, 783.99f, 783.99f, 0.12f, 4); return b;
                case "error":
                    b = Buffer(0.35f); Tone(b, 0, 0.16f, 220, 200, 0.2f, 3); Tone(b, 0.17f, 0.18f, 165, 150, 0.2f, 3); return b;
                case "pop":
                    b = Buffer(0.14f); Noise(b, 0, 0.09f, 0.6f, 5, 0.5f, 7); Tone(b, 0, 0.1f, 600, 120, 0.35f, 5, 0.001f); return b;
                case "quack":     // a duck some way off: a voice through the nose, which swells rather than strikes
                    b = Buffer(0.24f); Nasal(b, 0.2f, 250f, 195f, 0.03f, 0.3f); return b;
                case "peep":      // a duckling: a small whistle up and down again
                    b = Buffer(0.12f); Tone(b, 0, 0.06f, 2300, 3000, 0.3f, 1f, 0.02f); Tone(b, 0.045f, 0.07f, 2950, 2350, 0.3f, 1.5f, 0.02f); return b;
                case "plop":      // something soft that lands on a head
                    b = Buffer(0.16f); Tone(b, 0, 0.14f, 210, 390, 0.3f, 4, 0.014f); Tone(b, 0, 0.08f, 420, 700, 0.06f, 5, 0.014f); return b;
                case "thud":
                    b = Buffer(0.22f); Tone(b, 0, 0.2f, 130, 55, 0.5f, 5, 0.002f); Noise(b, 0, 0.05f, 0.25f, 6, 0.15f, 11); return b;
                case "tap":       // light things colliding
                    b = Buffer(0.08f); Tone(b, 0, 0.07f, 420, 300, 0.3f, 7, 0.001f); Noise(b, 0, 0.03f, 0.2f, 6, 0.4f, 13); return b;
                case "bell":
                    b = Buffer(2.4f); Tone(b, 0, 2.4f, 440, 440, 0.2f, 3.5f, 0.002f); Tone(b, 0, 2.0f, 1188, 1188, 0.1f, 4.5f, 0.002f);
                    Tone(b, 0, 1.5f, 1760, 1760, 0.07f, 6f, 0.002f); Tone(b, 0, 1.0f, 2376, 2376, 0.05f, 8f, 0.002f); return b;
                case "drum":
                    b = Buffer(0.5f); Tone(b, 0, 0.45f, 190, 70, 0.6f, 5, 0.001f); Noise(b, 0, 0.06f, 0.3f, 6, 0.3f, 17); return b;
                case "chime":
                    b = Buffer(1.4f); Tone(b, 0, 1.4f, 1318.5f, 1318.5f, 0.14f, 4, 0.002f); Tone(b, 0, 1.0f, 2637f, 2637f, 0.06f, 6, 0.002f);
                    Tone(b, 0, 0.7f, 3951f, 3951f, 0.03f, 8, 0.002f); return b;
                case "grab":
                    b = Buffer(0.06f); Tone(b, 0, 0.05f, 300, 380, 0.2f, 6, 0.002f); return b;
                case "release":
                    b = Buffer(0.06f); Tone(b, 0, 0.05f, 380, 260, 0.14f, 6, 0.002f); return b;
                case "zap":       // a blaster: a crack, a falling whine, and a thump you feel
                    b = Buffer(0.32f); Noise(b, 0, 0.04f, 0.5f, 5, 0.8f, 31);
                    Tone(b, 0, 0.26f, 2400, 180, 0.3f, 4, 0.001f); Tone(b, 0, 0.22f, 3600, 300, 0.1f, 5, 0.001f);
                    Tone(b, 0, 0.18f, 150, 50, 0.45f, 5, 0.001f); return b;
                case "gunshot":   // a rifle: a hard crack, the bark under it, and a short tail
                    b = Buffer(0.34f); Noise(b, 0, 0.03f, 0.95f, 3, 0.95f, 53); Noise(b, 0.004f, 0.16f, 0.6f, 6, 0.35f, 59);
                    Noise(b, 0.02f, 0.3f, 0.22f, 5, 0.08f, 61); Tone(b, 0, 0.12f, 190, 60, 0.55f, 6, 0.001f); return b;
                case "boom":      // something going up: a thump you feel, then the rumble rolling away
                    b = Buffer(1.1f); Noise(b, 0, 0.06f, 0.9f, 3, 0.7f, 67); Noise(b, 0.01f, 1.0f, 0.55f, 4, 0.05f, 71);
                    Tone(b, 0, 0.7f, 90, 32, 0.7f, 4, 0.002f); Tone(b, 0, 0.35f, 150, 50, 0.3f, 5, 0.002f); return b;
                case "groan":     // a zombie somewhere nearby: a low voice that wavers and breaks
                    b = Buffer(1.3f); Voice(b, 0, 1.3f, 104, 70, 0.3f, 6.5f, 0.06f, 0.25f);
                    Voice(b, 0.05f, 1.2f, 157, 104, 0.14f, 7.5f, 0.08f, 0.25f); Voice(b, 0.1f, 1.0f, 312, 205, 0.05f, 9f, 0.1f, 0.3f);
                    Noise(b, 0, 1.2f, 0.16f, 2, 0.06f, 29); return b;
                case "step":      // a footstep
                    b = Buffer(0.1f); Noise(b, 0, 0.07f, 0.5f, 6, 0.12f, 37); Tone(b, 0, 0.08f, 95, 60, 0.3f, 6, 0.002f); return b;
                case "hoof":
                    b = Buffer(0.1f); Tone(b, 0, 0.08f, 700, 380, 0.3f, 8, 0.001f); Noise(b, 0, 0.04f, 0.35f, 6, 0.5f, 41);
                    Tone(b, 0, 0.09f, 130, 80, 0.25f, 6, 0.001f); return b;
                case "flap":      // one beat of large wings
                    b = Buffer(0.45f);
                    {
                        var rng = new System.Random(43);
                        float y = 0f;
                        for (int i = 0; i < b.Length; i++)
                        {
                            float u = i / (float)b.Length, swell = Mathf.Pow(Mathf.Sin(u * Mathf.PI), 2f);
                            y += (((float)rng.NextDouble() * 2f - 1f) - y) * Mathf.Lerp(0.02f, 0.14f, swell);
                            b[i] = y * swell * 0.9f;
                        }
                    }
                    return b;
                case "toot":      // the horn of a toy car: twice, and pleased with itself
                    b = Buffer(0.34f);
                    foreach (float at in new[] { 0f, 0.16f })
                        foreach ((float f, float v) in new[] { (622f, 0.2f), (784f, 0.17f), (1244f, 0.09f), (1568f, 0.08f), (1866f, 0.05f), (2352f, 0.04f) })
                            Tone(b, at, at == 0f ? 0.1f : 0.17f, f * 0.98f, f * (at == 0f ? 1.02f : 1f), v, 0.7f, 0.008f);
                    return b;
                case "toy_motor": // loops: a small electric motor and its gears
                    b = Buffer(1f);
                    for (int i = 0; i < b.Length; i++)
                    {
                        double t = i / (double)Rate * 2.0 * Math.PI, gears = 0.8 + 0.2 * Math.Sin(t * 24);
                        // (whole numbers of cycles in one second, so that the loop has no seam)
                        b[i] = (float)((0.34 * Math.Sin(t * 168) + 0.22 * Math.Sin(t * 336 + 0.8) + 0.13 * Math.Sin(t * 505 + 2) + 0.12 * Math.Sin(t * 1012 + 1.1) + 0.05 * Math.Sin(t * 1526)) * gears);
                    }
                    return b;
                case "engine":    // loops: a motor ticking over; pitch it up with speed
                    b = Buffer(1f);
                    for (int i = 0; i < b.Length; i++)
                    {
                        float t = i / (float)Rate, x = 0f;
                        // whole numbers of cycles in one second, so the loop has no seam
                        for (int k = 1; k <= 6; k++) x += Mathf.Sin(2f * Mathf.PI * 46f * k * t + k * 0.7f) / k;
                        float chug = 0.7f + 0.3f * Mathf.Sin(2f * Mathf.PI * 23f * t);
                        b[i] = x * chug * 0.16f + Mathf.Sin(2f * Mathf.PI * 92f * t) * 0.05f;
                    }
                    return b;
                case "rush":      // loops: air going past
                    b = Buffer(2f);
                    {
                        var rng = new System.Random(47);
                        float y = 0f, z = 0f;
                        for (int i = 0; i < b.Length; i++)
                        {
                            y += (((float)rng.NextDouble() * 2f - 1f) - y) * 0.06f;
                            z += (y - z) * 0.3f;
                            b[i] = z * 1.6f;
                        }
                        // fold the tail over the head so the end runs into the start
                        int fade = Rate / 4;
                        for (int i = 0; i < fade; i++)
                        {
                            float u = i / (float)fade;
                            b[i] = b[i] * u + b[b.Length - fade + i] * (1f - u);
                        }
                        System.Array.Resize(ref b, b.Length - fade);
                    }
                    return b;
                case "sparkle":
                    b = Buffer(0.7f);
                    for (int i = 0; i < 7; i++) Tone(b, i * 0.07f, 0.25f, 1600 + i * 310, 1600 + i * 310, 0.07f, 6, 0.002f);
                    return b;
                case "confetti":
                    b = Buffer(1.0f); Noise(b, 0, 0.25f, 0.3f, 4, 0.7f, 19);
                    for (int i = 0; i < 6; i++) Tone(b, 0.05f + i * 0.09f, 0.4f, 1047 * Mathf.Pow(1.122f, i * 2), 1047 * Mathf.Pow(1.122f, i * 2), 0.08f, 5, 0.002f);
                    return b;
                case "whoosh":
                    b = Buffer(0.6f);
                    {
                        var rng = new System.Random(23);
                        float y = 0f;
                        for (int i = 0; i < b.Length; i++)
                        {
                            float u = i / (float)b.Length;
                            y += (((float)rng.NextDouble() * 2f - 1f) - y) * Mathf.Lerp(0.03f, 0.35f, Mathf.Sin(u * Mathf.PI));
                            b[i] = y * Mathf.Sin(u * Mathf.PI) * 0.5f;
                        }
                    }
                    return b;
                case "boot":      // the terminal waking in the dark: a deep swell, a rising figure, and a shimmer that hangs
                    b = Buffer(4.2f);
                    Tone(b, 0, 3.6f, 55f, 55f, 0.26f, 1.1f, 0.5f);
                    Tone(b, 0, 3.6f, 82.4f, 82.5f, 0.14f, 1.2f, 0.7f);
                    Noise(b, 0, 1.2f, 0.05f, 2.5f, 0.08f, 41);
                    {
                        // a pentatonic climb, each note left ringing under the next
                        float[] notes = { 220f, 277.18f, 329.63f, 440f, 554.37f, 659.25f, 880f };
                        for (int i = 0; i < notes.Length; i++)
                        {
                            float at = 0.55f + i * 0.17f;
                            Tone(b, at, 2.2f, notes[i], notes[i], 0.085f, 2.2f, 0.01f);
                            Tone(b, at, 1.2f, notes[i] * 2f, notes[i] * 2.004f, 0.03f, 3.5f, 0.006f);
                        }
                        for (int i = 0; i < 9; i++) Tone(b, 1.9f + i * 0.085f, 0.9f, 1760f + i * 247f, 1760f + i * 247f, 0.022f, 5f, 0.003f);
                        Tone(b, 1.75f, 2.4f, 110f, 110f, 0.12f, 1.6f, 0.25f);
                    }
                    return b;
                case "assemble":  // something being put together from parts: quick ratchet clicks climbing to a snap
                    b = Buffer(0.75f);
                    for (int i = 0; i < 9; i++)
                    {
                        float at = i * 0.055f, f = 420f * Mathf.Pow(1.09f, i);
                        Tone(b, at, 0.06f, f, f * 0.9f, 0.13f, 14f, 0.001f);
                        Noise(b, at, 0.025f, 0.09f, 9f, 0.5f, 60 + i);
                    }
                    Tone(b, 0.52f, 0.22f, 1318.5f, 1318.5f, 0.12f, 7f, 0.002f);
                    Tone(b, 0.52f, 0.22f, 1975.5f, 1975.5f, 0.06f, 8f, 0.002f);
                    return b;
                case "score":     // a point scored: two bright notes, the second a fifth up
                    b = Buffer(0.5f);
                    Tone(b, 0, 0.2f, 987.77f, 987.77f, 0.14f, 6f, 0.002f);
                    Tone(b, 0.09f, 0.4f, 1479.98f, 1479.98f, 0.14f, 5f, 0.002f);
                    Tone(b, 0.09f, 0.4f, 2959.96f, 2959.96f, 0.035f, 7f, 0.002f);
                    return b;
                case "reveal":    // light entering the dark room
                    b = Buffer(3.2f);
                    Tone(b, 0, 3.2f, 65.4f, 65.4f, 0.22f, 1.2f, 0.9f);
                    Tone(b, 0, 3.2f, 98f, 98f, 0.14f, 1.2f, 1.1f);
                    Tone(b, 0.3f, 2.9f, 261.6f, 261.6f, 0.08f, 1.5f, 0.8f);
                    Tone(b, 0.6f, 2.6f, 392f, 392f, 0.07f, 1.6f, 0.8f);
                    Tone(b, 0.9f, 2.3f, 523.25f, 523.25f, 0.06f, 1.8f, 0.7f);
                    Tone(b, 1.2f, 2.0f, 783.99f, 783.99f, 0.045f, 2f, 0.6f);
                    return b;
                default:
                    return null;
            }
        }
    }
}
