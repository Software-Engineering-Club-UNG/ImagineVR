using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The last word on the look of the air, applied to what is about to be drawn: whatever a preset,
    /// the clock or the model asked for, nothing blinds, nothing blacks out and the horizon reads.
    /// The sky's state itself is left as asked, so a later change starts from the request.
    /// </summary>
    public static class SkyGuard
    {
        // Light on flat ground, as the shaders add it up: below Dim it is lifted towards at least Floor, keeping the order.
        const float Floor = 0.22f, Dim = 0.34f;
        // More than this on the ground, or in any one channel, and nothing has a shape.
        const float Full = 1.25f, Peak = 1.45f;
        // A sky colour brighter than Knee is squeezed: pure white comes out at 0.8.
        const float Knee = 0.72f, Slope = 0.3f;

        static float Lum(Color c) => Library.Lum2(c);

        /// <param name="lit">0 in the dark room, which stays black; 1 in a world.</param>
        public static SkyState Readable(SkyState s, float lit)
        {
            Light(ref s, lit);
            s.Top = Soften(s.Top, Knee);
            s.Horizon = Soften(s.Horizon, Knee);
            s.Bottom = Soften(s.Bottom, Knee);
            s.FogColor = Soften(s.FogColor, Knee);
            s.CloudColor = Soften(s.CloudColor, Knee + 0.06f);

            // a white fog would glow in the middle of the night
            float most = Mathf.Lerp(1f, 0.5f, Mathf.InverseLerp(0.5f, 1f, s.Night));
            float l = Lum(s.FogColor);
            if (l > most) s.FogColor *= most / l;
            // and a thick black one is a blindfold
            float thick = lit * Mathf.InverseLerp(0.15f, 0.5f, s.FogDensity);
            if (l < 0.14f * thick) s.FogColor += new Color(0.8f, 0.9f, 1.2f, 0f) * (0.14f * thick - l);
            return s;
        }

        static Color Soften(Color c, float knee)
        {
            float l = Lum(c);
            float k = l > knee ? (knee + (l - knee) * Slope) / l : 1f;
            k = Mathf.Min(k, 0.97f / Mathf.Max(c.maxColorComponent, 0.01f));
            c.r *= k; c.g *= k; c.b *= k;
            return c;
        }

        static void Light(ref SkyState s, float lit)
        {
            // Global colours reach the shaders as they are, so these are the sums the shaders make.
            Color sky = s.AmbSky, ground = s.AmbGround, sun = s.LightColor * s.LightIntensity;
            float up = Mathf.Max(s.LightDirection.y, 0f);
            var night = new Color(0.87f, 0.98f, 1.63f, 0f);     // a blue of luminance 1

            float e = Lum(sky) + Lum(sun) * up;
            if (e < Dim) sky += night * ((Floor + (Dim - Floor) * e / Dim - e) * lit);
            float under = Lum(sky) * 0.45f - Lum(ground);
            if (under > 0f) ground += night * (under * lit);

            Color all = sky + sun;
            float k = Mathf.Min(1f, Peak / Mathf.Max(all.r, all.g, all.b, 0.001f));
            k = Mathf.Min(k, Full / Mathf.Max(Lum(sky) + Lum(sun) * up, 0.001f));

            s.AmbSky = sky * k;
            s.AmbGround = ground * k;
            s.LightColor = sun * k;
            s.LightIntensity = 1f;
        }

        /// <summary>
        /// What far ground and far things fade into: the air at the horizon, a shade deeper than the
        /// sky just above it, so that there is a line between the two.
        /// </summary>
        public static Color Ground(in SkyState s)
        {
            Color c = s.FogColor * Mathf.Lerp(0.76f, 0.88f, Mathf.InverseLerp(0.4f, 0.9f, s.Haze + s.FogDensity * 0.6f));
            c.a = 1f;
            return c;
        }

        /// <summary>0 under a dark sky .. 1 under a bright one, where glowing things keep their colour instead of washing out.</summary>
        public static float Brightness(in SkyState s) => Mathf.InverseLerp(0.1f, 0.45f, Lum(s.FogColor.linear));

        /// <summary>Fog per metre. However thick it is asked to be, what is at arm's length and a few steps off stays clear.</summary>
        public static float FogPerMetre(float density)
        {
            float k = 0.0035f * Mathf.Clamp01(density * 20f) + 0.12f * Mathf.Pow(density, 2.2f);
            const float soft = 0.022f;
            return k <= soft ? k : soft * (2f - Mathf.Exp(-(k - soft) / soft));
        }
    }
}
