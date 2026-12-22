using System;

namespace ImagineVR
{
    /// <summary>What a thing sounds like it is made of. The order is the index of its clips.</summary>
    public enum Stuff { Wood, Metal, Glass, Stone, Rubber, Flesh, Soft, Water }

    /// <summary>What a foot comes down on.</summary>
    public enum Tread { Stone, Wood, Metal, Ice, Grass, Sand, Snow, Gravel, Soft, Water }

    /// <summary>
    /// The samples of knocks, scrapes, rolls and footsteps. Plain arithmetic and no Unity calls, so
    /// that all of it is made on a worker thread. The same clip comes out every time.
    /// </summary>
    public static class Clatter
    {
        public const int Rate = 24000;
        public const int Stuffs = 8, Treads = 10, Pairs = Stuffs * (Stuffs + 1) / 2;
        public const int ScrapeAt = Pairs, RollAt = ScrapeAt + Stuffs, TreadAt = RollAt + Stuffs, Count = TreadAt + Treads;

        struct Body
        {
            public float[] Ring;                        // frequency, seconds to die away, loudness, three at a time
            public float Noise, Bright, NoiseSeconds;   // the knock itself
            public float Give;                          // how freely what touches it may ring: 1 freely, 0 not at all
        }

        static Body Of(float give, float noise, float bright, float seconds, params float[] ring)
            => new Body { Give = give, Noise = noise, Bright = bright, NoiseSeconds = seconds, Ring = ring };

        static readonly Body[] Bodies =
        {
            Of(0.75f, 0.5f, 0.3f, 0.012f, 190, 0.07f, 0.8f, 465, 0.045f, 0.5f, 940, 0.02f, 0.25f),            // wood
            Of(1f, 0.25f, 0.8f, 0.006f, 523, 0.45f, 0.45f, 1370, 0.35f, 0.35f, 2215, 0.25f, 0.2f, 3580, 0.15f, 0.12f),  // metal
            Of(0.95f, 0.3f, 0.95f, 0.004f, 1870, 0.18f, 0.5f, 3140, 0.13f, 0.35f, 4730, 0.08f, 0.2f),          // glass
            Of(0.8f, 0.9f, 0.55f, 0.016f, 128, 0.035f, 0.7f, 910, 0.012f, 0.3f, 2130, 0.008f, 0.2f),           // stone
            Of(0.35f, 0.15f, 0.1f, 0.015f, 112, 0.09f, 0.9f, 233, 0.045f, 0.35f),                              // rubber
            Of(0.25f, 0.7f, 0.12f, 0.035f, 84, 0.05f, 0.6f, 160, 0.025f, 0.2f),                                // flesh
            Of(0.12f, 0.8f, 0.06f, 0.07f, 62, 0.04f, 0.3f),                                                    // soft
            Of(0.1f, 0.9f, 0.25f, 0.18f, 320, 0.05f, 0.15f),                                                   // water
        };

        public static int Pair(Stuff a, Stuff b)
        {
            int low = Math.Min((int)a, (int)b), high = Math.Max((int)a, (int)b);
            return low * Stuffs - low * (low - 1) / 2 + high - low;
        }

        /// <summary>Every clip, in the order of the indices above.</summary>
        public static float[][] RenderAll()
        {
            var all = new float[Count][];
            for (int a = 0; a < Stuffs; a++)
                for (int b = a; b < Stuffs; b++) all[Pair((Stuff)a, (Stuff)b)] = Impact((Stuff)a, (Stuff)b);
            for (int s = 0; s < Stuffs; s++)
            {
                all[ScrapeAt + s] = Scrape((Stuff)s);
                all[RollAt + s] = Roll((Stuff)s);
            }
            for (int t = 0; t < Treads; t++) all[TreadAt + t] = Step((Tread)t);
            return all;
        }

        /// <summary>Two things meeting: each sounds as itself, its ring cut short by how little the other gives.</summary>
        public static float[] Impact(Stuff a, Stuff b)
        {
            Body x = Bodies[(int)a], y = Bodies[(int)b];
            float longest = Math.Max(Longest(x) * y.Give, Longest(y) * x.Give);
            var data = new float[(int)(Rate * Math.Min(Math.Max(longest * 5f, 0.12f), 1.4f))];
            var rng = new Random(101 + Pair(a, b));
            Strike(data, x, y.Give, rng);
            Strike(data, y, x.Give, rng);
            if (a == Stuff.Water || b == Stuff.Water) Bubbles(data, 7, 0.25f, rng);
            Level(data, 0.3f + 0.55f * (float)Math.Sqrt(x.Give * y.Give));
            return data;
        }

        static float Longest(in Body body)
        {
            float longest = body.NoiseSeconds;
            for (int i = 1; i < body.Ring.Length; i += 3) longest = Math.Max(longest, body.Ring[i]);
            return longest;
        }

        static void Strike(float[] data, in Body body, float give, Random rng)
        {
            for (int i = 0; i < body.Ring.Length; i += 3) Ring(data, 0, body.Ring[i], body.Ring[i + 1] * (0.2f + 0.8f * give), body.Ring[i + 2] * (0.4f + 0.6f * give));
            Burst(data, 0, body.NoiseSeconds, body.Noise, body.Bright * (0.35f + 0.65f * give), rng);
        }

        /// <summary>A sine struck once and dying away.</summary>
        static void Ring(float[] data, int from, float freq, float seconds, float volume)
        {
            double step = 2.0 * Math.PI * freq / Rate;
            float env = volume, fall = (float)Math.Exp(-1.0 / (Math.Max(seconds, 0.002f) * Rate));
            for (int i = from, n = 0; i < data.Length && env > 0.002f; i++, n++)
            {
                data[i] += (float)Math.Sin(step * n) * env * Math.Min(1f, n / 24f);
                env *= fall;
            }
        }

        /// <summary>A puff of noise, dulled by `bright` below 1, dying away.</summary>
        static void Burst(float[] data, int from, float seconds, float volume, float bright, Random rng)
        {
            float low = 0f, env = volume, fall = (float)Math.Exp(-1.0 / (Math.Max(seconds, 0.002f) * Rate));
            float lift = 1f / (float)Math.Sqrt(Math.Max(bright, 0.05f));     // dull noise is quiet noise: make it up
            for (int i = from, n = 0; i < data.Length && env > 0.002f; i++, n++)
            {
                low += ((float)rng.NextDouble() * 2f - 1f - low) * bright;
                data[i] += low * lift * env * Math.Min(1f, n / 16f);
                env *= fall;
            }
        }

        static void Bubbles(float[] data, int count, float volume, Random rng)
        {
            for (int b = 0; b < count; b++)
            {
                int from = (int)(rng.NextDouble() * data.Length * 0.6), n = (int)((0.02 + rng.NextDouble() * 0.04) * Rate);
                double phase = 0, f = 350 + rng.NextDouble() * 700;
                for (int i = 0; i < n && from + i < data.Length; i++)
                {
                    float u = i / (float)n;
                    phase += 2.0 * Math.PI * f * (1f + u) / Rate;
                    data[from + i] += (float)(Math.Sin(phase) * Math.Sin(u * Math.PI)) * volume;
                }
            }
        }

        /// <summary>Sets the loudest sample, and fades the very end so that nothing clicks.</summary>
        static void Level(float[] data, float peak)
        {
            float most = 0.0001f;
            for (int i = 0; i < data.Length; i++) most = Math.Max(most, Math.Abs(data[i]));
            float gain = peak / most;
            int fade = Math.Min(data.Length, Rate / 100);
            for (int i = 0; i < data.Length; i++) data[i] *= gain * Math.Min(1f, (data.Length - i) / (float)fade);
        }

        /// <summary>One thing dragged over another: rough noise in the colour of the material, with its ring under it.</summary>
        static float[] Scrape(Stuff s)
        {
            Body body = Bodies[(int)s];
            var rng = new Random(211 + (int)s);
            int fade = Rate / 10;
            var data = new float[Rate + fade];
            float bright = 0.05f + body.Bright * 0.6f, low = 0f, lower = 0f, grit = 1f;
            for (int i = 0; i < data.Length; i++)
            {
                if (i % 240 == 0) grit = 0.45f + 0.55f * (float)rng.NextDouble();
                low += ((float)rng.NextDouble() * 2f - 1f - low) * bright;
                lower += (low - lower) * bright * 0.25f;
                data[i] = (low - lower) * grit;
            }
            if (body.Give > 0.7f)       // what rings, sings as it is dragged: whole cycles in the second, so it wraps
                for (int k = 0; k < 2 && k * 3 < body.Ring.Length; k++)
                {
                    double step = 2.0 * Math.PI * Math.Round(body.Ring[k * 3]) / Rate;
                    float volume = body.Ring[k * 3 + 1] * 0.25f;
                    for (int i = 0; i < data.Length; i++) data[i] += (float)Math.Sin(step * i) * volume;
                }
            return Looped(data, fade, 0.25f + 0.35f * body.Give);
        }

        /// <summary>A round thing going along: a low rumble, and the same knocks coming round again.</summary>
        static float[] Roll(Stuff s)
        {
            Body body = Bodies[(int)s];
            var rng = new Random(307 + (int)s);
            int fade = Rate / 10;
            var data = new float[Rate + fade];
            float low = 0f, lower = 0f, dull = 0.015f + body.Bright * 0.05f;
            for (int i = 0; i < data.Length; i++)
            {
                low += ((float)rng.NextDouble() * 2f - 1f - low) * dull;
                lower += (low - lower) * dull;
                data[i] = lower * (3f + (float)Math.Sin(2.0 * Math.PI * 7 * i / Rate));
            }
            for (int knock = 0; knock < 9; knock++)
            {
                int at = knock * Rate / 9 + rng.Next(Rate / 40);
                Ring(data, at, body.Ring[0] * (0.95f + 0.1f * (float)rng.NextDouble()), body.Ring[1] * 0.3f, 0.12f * body.Give);
            }
            return Looped(data, fade, 0.3f + 0.3f * body.Give);
        }

        /// <summary>Folds the tail over the head so the end runs into the start.</summary>
        static float[] Looped(float[] data, int fade, float peak)
        {
            var loop = new float[data.Length - fade];
            float most = 0.0001f;
            for (int i = 0; i < loop.Length; i++)
            {
                float u = i < fade ? i / (float)fade : 1f;
                loop[i] = i < fade ? data[i] * u + data[loop.Length + i] * (1f - u) : data[i];
                most = Math.Max(most, Math.Abs(loop[i]));
            }
            for (int i = 0; i < loop.Length; i++) loop[i] *= peak / most;
            return loop;
        }

        static float[] Step(Tread tread)
        {
            var rng = new Random(401 + (int)tread);
            var data = new float[(int)(Rate * 0.26f)];
            float peak = 0.6f;
            switch (tread)
            {
                case Tread.Stone: Burst(data, 0, 0.012f, 0.8f, 0.5f, rng); Ring(data, 0, 120, 0.025f, 0.5f); Burst(data, Rate / 25, 0.01f, 0.3f, 0.6f, rng); break;
                case Tread.Wood: Ring(data, 0, 165, 0.05f, 0.8f); Ring(data, 0, 420, 0.025f, 0.3f); Burst(data, 0, 0.01f, 0.4f, 0.25f, rng); break;
                case Tread.Metal: Ring(data, 0, 410, 0.09f, 0.4f); Ring(data, 0, 1130, 0.07f, 0.25f); Ring(data, 0, 2480, 0.04f, 0.12f); Burst(data, 0, 0.008f, 0.4f, 0.8f, rng); break;
                case Tread.Ice: Ring(data, 0, 2300, 0.02f, 0.3f); Burst(data, 0, 0.008f, 0.6f, 0.9f, rng); Ring(data, 0, 140, 0.02f, 0.3f); peak = 0.45f; break;
                case Tread.Grass: Burst(data, 0, 0.05f, 0.5f, 0.3f, rng); Ring(data, 0, 80, 0.025f, 0.35f); peak = 0.4f; break;
                case Tread.Sand: Burst(data, 0, 0.06f, 0.7f, 0.45f, rng); Burst(data, Rate / 30, 0.04f, 0.4f, 0.6f, rng); peak = 0.38f; break;
                case Tread.Snow:
                    for (int i = 0; i < 14; i++) Burst(data, rng.Next(Rate / 9), 0.006f, 0.3f + 0.5f * (float)rng.NextDouble(), 0.35f, rng);
                    Ring(data, 0, 70, 0.03f, 0.25f); peak = 0.45f; break;
                case Tread.Gravel:
                    for (int i = 0; i < 10; i++) Burst(data, rng.Next(Rate / 10), 0.004f, 0.3f + 0.7f * (float)rng.NextDouble(), 0.85f, rng);
                    Ring(data, 0, 100, 0.025f, 0.35f); peak = 0.5f; break;
                case Tread.Soft: Burst(data, 0, 0.035f, 0.5f, 0.07f, rng); Ring(data, 0, 72, 0.035f, 0.4f); peak = 0.3f; break;
                default: Burst(data, 0, 0.07f, 0.8f, 0.3f, rng); Bubbles(data, 6, 0.3f, rng); break;
            }
            Level(data, peak);
            return data;
        }
    }
}
