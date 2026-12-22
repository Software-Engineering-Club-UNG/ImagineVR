using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The sky at any hour of the day, blended between the presets. Colours, sun, light, ambient and
    /// how much it is night (which drives lamps and window glow) come from the clock; clouds, fog
    /// and what else was asked of the sky stay as they were.
    /// </summary>
    public static class DayCycle
    {
        public const float Dawn = 6f, Dusk = 18.75f;
        static readonly float[] Hours = { 0f, 4.5f, 6f, 8f, 12f, 16f, 17.7f, 18.7f, 19.5f, 21f, 24f };
        static readonly string[] Names = { "night_stars", "night_stars", "dawn", "morning", "clear_noon", "clear_noon", "golden_hour", "sunset_pink", "dusk", "night_stars", "night_stars" };
        static SkyState[] _keys;

        public static SkyState At(float hour, in SkyState look)
        {
            if (_keys == null)
            {
                Library.EnsureLoaded();
                _keys = new SkyState[Names.Length];
                for (int i = 0; i < Names.Length; i++) _keys[i] = Library.Resolve(Library.SkyPresets, Names[i]).State;
            }
            hour = Mathf.Repeat(hour, 24f);
            int next = 1;
            while (next < Hours.Length - 1 && Hours[next] < hour) next++;
            SkyState s = SkyState.Lerp(_keys[next - 1], _keys[next], Mathf.InverseLerp(Hours[next - 1], Hours[next], hour));
            // the sun rises on the right, stands ahead at noon and sets on the left
            s.SunAzimuth = 90f - (hour - Dawn) * 15f;
            s.Clouds = look.Clouds;
            s.FogDensity = look.FogDensity;
            s.Haze = look.Haze;
            s.Moon = look.Moon;
            s.Aurora = look.Aurora;
            s.Nebula = look.Nebula;
            s.Wind = look.Wind;
            return s;
        }

        /// <summary>About what time a sky that was not set by the clock looks like.</summary>
        public static float HourOf(in SkyState s)
        {
            float el = s.SunElevation;
            if (el < -20f) return 22f;
            if (el < -3f) return 19.5f;
            if (el < 5f) return s.SunAzimuth > 45f && s.SunAzimuth < 135f ? Dawn : 18.5f;
            if (el < 12f) return 17.7f;
            return el < 35f ? 8f : 12f;
        }
    }
}
