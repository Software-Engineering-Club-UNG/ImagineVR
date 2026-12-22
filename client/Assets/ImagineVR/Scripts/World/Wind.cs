using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The wind: one value for the whole world. The sky preset gives it a breeze that only stirs the
    /// trees; `wind` on a weather statement sets it properly, and then it also drifts what is falling
    /// and pushes light loose things. The shaders read it from `_ImWind`.
    /// </summary>
    public static class Wind
    {
        /// <summary>Metres a second at strength 1.</summary>
        public const float MaxSpeed = 8f;
        static readonly int GWind = Shader.PropertyToID("_ImWind");
        static readonly Vector3 Usual = new Vector3(0.8f, 0f, 0.6f);

        static float _target, _strength, _gusts, _gust = 1f, _amount;
        static Vector3 _towards = Usual, _heading = Usual;
        static bool _set;

        /// <summary>0..1, as asked for. 0 until something sets it.</summary>
        public static float Strength => _set ? _target : 0f;
        /// <summary>Where it blows to, and how fast, this moment. Zero unless it was set.</summary>
        public static Vector3 Velocity { get; private set; }

        public static void Apply(Statement s)
        {
            if (!s.Has("wind") && !s.Has("wind_dir") && !s.Has("gusts")) return;
            if (s.Has("wind")) _target = Mathf.Clamp01(s.Num("wind"));
            else if (!_set) _target = 0.4f;
            if (s.Has("wind_dir")) _towards = SkyState.Direction(0f, s.Num("wind_dir"));
            if (s.Has("gusts")) _gusts = Mathf.Clamp01(s.Num("gusts"));
            if (!_set) _heading = _towards;
            _set = true;
        }

        /// <summary>Back to the sky's own breeze, over a few seconds.</summary>
        public static void Clear() { _set = false; _gusts = 0f; }

        /// <summary>A new world: nothing left over from the last one.</summary>
        public static void Reset()
        {
            Clear();
            _target = _strength = _amount = 0f;
            _gust = 1f;
            _towards = _heading = Usual;
            Velocity = Vector3.zero;
        }

        public static void Tick(float dt)
        {
            _amount = Mathf.MoveTowards(_amount, _set ? 1f : 0f, dt * 0.4f);
            _strength = Mathf.MoveTowards(_strength, _set ? _target : 0f, dt * 0.4f);
            _heading = Vector3.RotateTowards(_heading, _set ? _towards : Usual, dt * 0.8f, 0f);
            _gust = Mathf.Max(0f, 1f + _gusts * (Mathf.PerlinNoise(Time.time * 0.4f, 0.37f) * 2f - 1f));
            Velocity = _heading * (_strength * _gust * MaxSpeed);
        }

        /// <summary>To the shaders: how far trees and grass lean as they sway. `sky` is the preset's own breeze.</summary>
        public static void Publish(float sky)
        {
            float sway = Mathf.Lerp(0.1f * sky, 0.01f + 0.28f * _strength * _gust, _amount);
            Shader.SetGlobalVector(GWind, new Vector4(_heading.x, _heading.z, sway, 0f));
        }

        /// <summary>One physics step of wind on a loose thing. Only light ones feel it, and no shot does.</summary>
        public static void Push(Prop p)
        {
            if (Velocity.sqrMagnitude < 0.25f || p.GroupId == "shot") return;
            float mass = p.Body.mass;
            if (mass >= 2f) return;
            World world = p.System != null ? p.System.World : null;
            if (world != null && world.Structures.Active && world.Structures.Contains(p.Body.position)) return;
            Vector3 past = Velocity - p.Body.linearVelocity;
            past.y = 0f;
            p.Body.AddForce(past * (0.8f * Mathf.InverseLerp(2f, 0.2f, mass)), ForceMode.Acceleration);
        }
    }
}
